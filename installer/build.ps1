# build.ps1 - Builds TurzxSensorBridge, stages all components into installer\build\,
# then compiles the standalone Inno Setup installer.
#
# Usage (from repo root):
#   powershell -ExecutionPolicy Bypass -File installer\build.ps1
#
# Optional parameter:
#   -SkipInnoSetup   Build + stage only, don't compile the installer

param(
    [switch]$SkipInnoSetup
)

$ErrorActionPreference = 'Stop'
$repoRoot   = Split-Path $PSScriptRoot
$stagingDir = Join-Path $PSScriptRoot "build"

Write-Host "=== TurzxSensorBridge Installer Build ==="
Write-Host "  SensorBridge repo: $repoRoot"
Write-Host "  Staging dir:       $stagingDir"
Write-Host ""

# ---- Clean staging dir ----
if (Test-Path $stagingDir) { Remove-Item $stagingDir -Recurse -Force }
New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null

# ---- Build solution ----
Write-Host "=== Building TurzxSensorBridge ==="
dotnet clean (Join-Path $repoRoot "TurzxSensorBridge.sln") -c Release 2>$null
dotnet build (Join-Path $repoRoot "TurzxSensorBridge.sln") -c Release
if ($LASTEXITCODE -ne 0) { Write-Error "TurzxSensorBridge build failed"; exit 1 }

# ---- Stage components ----
$patchModule = Join-Path $repoRoot "src\PatchModule\bin\Release\net48\PatchModule.dll"
$serviceOut  = Join-Path $repoRoot "src\SensorService\bin\Release\net48\win-x64"
$configOut   = Join-Path $repoRoot "src\SensorConfig\bin\Release\net48\win-x64"

foreach ($path in @($patchModule, $serviceOut, $configOut)) {
    if (-not (Test-Path $path)) { Write-Error "Expected build output not found: $path"; exit 1 }
}

Write-Host "`n=== Staging components ==="
Copy-Item $patchModule (Join-Path $stagingDir "PatchModule.dll") -Force

$serviceDir = Join-Path $stagingDir "SensorService"
New-Item -ItemType Directory -Path $serviceDir -Force | Out-Null
Copy-Item (Join-Path $serviceOut "*") $serviceDir -Recurse -Force

$configDir = Join-Path $stagingDir "SensorConfig"
New-Item -ItemType Directory -Path $configDir -Force | Out-Null
Copy-Item (Join-Path $configOut "*") $configDir -Recurse -Force

Remove-Item (Join-Path $stagingDir "*.pdb") -Force -ErrorAction SilentlyContinue
Get-ChildItem $stagingDir -Recurse -Filter "*.pdb" -File | Remove-Item -Force -ErrorAction SilentlyContinue

Write-Host "`n=== Staging complete ==="
Get-ChildItem $stagingDir -Recurse -File | ForEach-Object {
    Write-Host "  $($_.FullName.Replace($stagingDir, '.'))"
}

# ---- Compile installer ----
if ($SkipInnoSetup) {
    Write-Host "`n-SkipInnoSetup: skipping Inno Setup compilation"
    return
}

$iscc = @(
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if (-not $iscc) {
    Write-Warning "Inno Setup (ISCC.exe) not found. Install it to compile the installer."
    Write-Warning "Staged files are in: $stagingDir"
    return
}

$issFile = Join-Path $PSScriptRoot "TurzxSensorBridge.iss"
Write-Host "`n=== Compiling installer ==="
Write-Host "  ISCC:  $iscc"
Write-Host "  ISS:   $issFile"
& $iscc $issFile
if ($LASTEXITCODE -ne 0) { Write-Error "Inno Setup compilation failed"; exit 1 }

Write-Host "`n=== Done! ==="
$outputDir = Join-Path $PSScriptRoot "output"
if (Test-Path $outputDir) {
    Get-ChildItem $outputDir -Filter "TurzxSensorBridgeSetup-*.exe" | ForEach-Object { Write-Host "  Installer: $($_.FullName)" }
}

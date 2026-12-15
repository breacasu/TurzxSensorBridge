; ============================================================================
; TurzxSensorBridge Installer
; ============================================================================
; Standalone installer for TurzxSensorBridge:
;   - patches\PatchModule.dll              -> TURZX directory
;   - patches\SensorService\*              -> TURZX directory
;   - SensorConfig\*                       -> Program Files\TurzxSensorBridge
;
; TurzxPatcher is installed separately via its own installer
; (TurzxPatcherSetup-*.exe) and is required.
;
; Features:
;   - Detects the existing TurzxPatcher/TURZX directory (registry + common paths + browse)
;   - Validates that TURZX.exe and TurzxPatcher.exe exist in the selected directory
;   - .NET Framework 4.8 check
;   - Admin privileges required
;   - Optional Start Menu shortcut and post-install launch for SensorConfig
;   - Uninstall removes only TurzxSensorBridge components
;
; Build:  powershell -ExecutionPolicy Bypass -File installer\build.ps1
; Manual: ISCC.exe installer\TurzxSensorBridge.iss
; ============================================================================

[Setup]
AppName=TurzxSensorBridge
AppVersion=2.5.1
AppPublisher=breacasu
AppPublisherURL=https://github.com/breacasu
AppSupportURL=https://github.com/breacasu/TurzxSensorBridge/issues
AppUpdatesURL=https://github.com/breacasu/TurzxSensorBridge/releases
LicenseFile=..\LICENSE
DefaultDirName={commonpf}\TurzxSensorBridge
DefaultGroupName=TurzxSensorBridge
OutputDir=output
OutputBaseFilename=TurzxSensorBridgeSetup-{#SetupSetting("AppVersion")}
Compression=lzma2
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
DisableProgramGroupPage=no
ChangesAssociations=yes
SetupIconFile=..\src\SensorService\icon.ico
UninstallDisplayIcon={app}\SensorConfig\SensorConfig.exe

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[Tasks]
Name: "startmenu"; Description: "Create a &Start Menu shortcut for SensorConfig"; GroupDescription: "Additional shortcuts:"

[Files]
; --- PatchModule (plugin DLL, goes into TURZX\patches\) ---
Source: "build\PatchModule.dll"; DestDir: "{code:GetTurzxDir}\patches"; Flags: ignoreversion

; --- SensorService (goes into TURZX\patches\SensorService\) ---
Source: "build\SensorService\*"; DestDir: "{code:GetTurzxDir}\patches\SensorService"; Flags: ignoreversion recursesubdirs createallsubdirs

; --- SensorConfig (standalone WPF app, goes into Program Files) ---
Source: "build\SensorConfig\*"; DestDir: "{app}\SensorConfig"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\SensorConfig"; Filename: "{app}\SensorConfig\SensorConfig.exe"; Tasks: startmenu
Name: "{group}\Uninstall TurzxSensorBridge"; Filename: "{uninstallexe}"

[Run]
Filename: "{app}\SensorConfig\SensorConfig.exe"; Description: "Launch SensorConfig now"; Flags: postinstall nowait skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\SensorConfig"
Type: dirifempty; Name: "{app}"
Type: files; Name: "{code:GetTurzxDir}\patches\PatchModule.dll"
Type: filesandordirs; Name: "{code:GetTurzxDir}\patches\SensorService"

[Code]
// ---------------------------------------------------------------------------
// .NET Framework 4.8 detection
// ---------------------------------------------------------------------------
function IsDotNet48Installed: Boolean;
var
  releaseKey: Cardinal;
begin
  Result := False;
  // Release >= 528040 = .NET 4.8 on Windows 10 1809+ / Windows 11
  if RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', releaseKey) then
  begin
    if releaseKey >= 528040 then
      Result := True;
  end;
end;

// ---------------------------------------------------------------------------
// TURZX / TurzxPatcher directory auto-detection
// ---------------------------------------------------------------------------
var
  TurzxDirPage: TInputDirWizardPage;

function IsValidPatcherDir(dir: String): Boolean;
begin
  Result := FileExists(AddBackslash(dir) + 'TURZX.exe') and
            FileExists(AddBackslash(dir) + 'TurzxPatcher.exe');
end;

function FindTurzxDir: String;
var
  regPath: String;
begin
  Result := '';

  // 0. Installation directory stored by the TurzxPatcher installer
  if RegQueryStringValue(HKCU, 'Software\TurzxPatcher', 'InstallDir', regPath) then
  begin
    if IsValidPatcherDir(regPath) then
    begin
      Result := regPath;
      Exit;
    end;
  end;
  if RegQueryStringValue(HKLM, 'Software\TurzxPatcher', 'InstallDir', regPath) then
  begin
    if IsValidPatcherDir(regPath) then
    begin
      Result := regPath;
      Exit;
    end;
  end;

  // 1. Previously stored TurzxSensorBridge TURZX directory (for upgrades)
  if RegQueryStringValue(HKCU, 'Software\TurzxSensorBridge', 'TurzxDir', regPath) then
  begin
    if IsValidPatcherDir(regPath) then
    begin
      Result := regPath;
      Exit;
    end;
  end;
  if RegQueryStringValue(HKLM, 'Software\TurzxSensorBridge', 'TurzxDir', regPath) then
  begin
    if IsValidPatcherDir(regPath) then
    begin
      Result := regPath;
      Exit;
    end;
  end;

  // 2. TURZX uninstall registry entries
  if RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\TURZX', 'InstallLocation', regPath) then
  begin
    if IsValidPatcherDir(regPath) then
    begin
      Result := regPath;
      Exit;
    end;
  end;
  if RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\TURZX', 'InstallLocation', regPath) then
  begin
    if IsValidPatcherDir(regPath) then
    begin
      Result := regPath;
      Exit;
    end;
  end;

  // 3. Common installation paths
  if IsValidPatcherDir('C:\Program Files\TURZX') then
    Result := 'C:\Program Files\TURZX'
  else if IsValidPatcherDir('C:\Program Files (x86)\TURZX') then
    Result := 'C:\Program Files (x86)\TURZX'
  else if IsValidPatcherDir('C:\TURZX') then
    Result := 'C:\TURZX';
end;

// ---------------------------------------------------------------------------
// Script entry points
// ---------------------------------------------------------------------------
function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;

  if not IsDotNet48Installed() then
  begin
    if MsgBox('.NET Framework 4.8 is not installed.' + #13#10#13#10 +
              'TURZX and TurzxSensorBridge require .NET Framework 4.8.' + #13#10 +
              'Do you want to open the download page now?',
              mbConfirmation, MB_YESNO) = IDYES then
    begin
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet-framework/net48', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    end;
    Result := False;
    Exit;
  end;
end;

procedure InitializeWizard;
var
  detectedDir: String;
begin
  detectedDir := FindTurzxDir();
  if detectedDir = '' then
    detectedDir := 'C:\Program Files\TURZX';

  TurzxDirPage := CreateInputDirPage(wpSelectDir,
    'Select TURZX / TurzxPatcher Installation Directory',
    'TurzxPatcher must already be installed. Select the TURZX installation directory (where TURZX.exe and TurzxPatcher.exe are located).',
    'TURZX / TurzxPatcher installation directory:',
    False,
    '');
  TurzxDirPage.Add('');
  TurzxDirPage.Values[0] := detectedDir;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  dir: String;
begin
  Result := True;
  if CurPageID = TurzxDirPage.ID then
  begin
    dir := TurzxDirPage.Values[0];
    if not FileExists(AddBackslash(dir) + 'TURZX.exe') then
    begin
      MsgBox('TURZX.exe was not found in:' + #13#10 + dir + #13#10#13#10 +
             'Please select your TURZX installation directory (the folder containing TURZX.exe).',
             mbError, MB_OK);
      Result := False;
      Exit;
    end;
    if not FileExists(AddBackslash(dir) + 'TurzxPatcher.exe') then
    begin
      MsgBox('TurzxPatcher.exe was not found in:' + #13#10 + dir + #13#10#13#10 +
             'TurzxSensorBridge requires TurzxPatcher. Install TurzxPatcher first, then run this installer again:' + #13#10 +
             'https://github.com/breacasu/TurzxPatcher/releases',
             mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end;
end;

function GetTurzxDir(Param: String): String;
var
  regPath: String;
begin
  if Assigned(TurzxDirPage) and (TurzxDirPage.Values[0] <> '') then
    Result := TurzxDirPage.Values[0]
  else if RegQueryStringValue(HKLM, 'Software\TurzxSensorBridge', 'TurzxDir', regPath) then
    Result := regPath
  else if RegQueryStringValue(HKCU, 'Software\TurzxSensorBridge', 'TurzxDir', regPath) then
    Result := regPath
  else if RegQueryStringValue(HKLM, 'Software\TurzxPatcher', 'InstallDir', regPath) then
    Result := regPath
  else if RegQueryStringValue(HKCU, 'Software\TurzxPatcher', 'InstallDir', regPath) then
    Result := regPath
  else
    Result := 'C:\Program Files\TURZX';
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  // Skip the default Program Files directory page - we use our custom TURZX dir page
  if PageID = wpSelectDir then
    Result := True
  else
    Result := False;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := 'Installation directory:' + Space + ExpandConstant('{app}') + NewLine +
            'TURZX directory:' + Space + GetTurzxDir('') + NewLine + NewLine +
            MemoGroupInfo + MemoTasksInfo;
end;

// ---------------------------------------------------------------------------
// Store installation directories for upgrades and uninstall cleanup
// ---------------------------------------------------------------------------
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    RegWriteStringValue(HKCU, 'Software\TurzxSensorBridge', 'InstallDir', ExpandConstant('{app}'));
    RegWriteStringValue(HKCU, 'Software\TurzxSensorBridge', 'TurzxDir', GetTurzxDir(''));
    RegWriteStringValue(HKLM, 'Software\TurzxSensorBridge', 'InstallDir', ExpandConstant('{app}'));
    RegWriteStringValue(HKLM, 'Software\TurzxSensorBridge', 'TurzxDir', GetTurzxDir(''));
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    if RegKeyExists(HKCU, 'Software\TurzxSensorBridge') then
    begin
      RegDeleteValue(HKCU, 'Software\TurzxSensorBridge', 'InstallDir');
      RegDeleteValue(HKCU, 'Software\TurzxSensorBridge', 'TurzxDir');
      RegDeleteKeyIfEmpty(HKCU, 'Software\TurzxSensorBridge');
    end;
    if RegKeyExists(HKLM, 'Software\TurzxSensorBridge') then
    begin
      RegDeleteValue(HKLM, 'Software\TurzxSensorBridge', 'InstallDir');
      RegDeleteValue(HKLM, 'Software\TurzxSensorBridge', 'TurzxDir');
      RegDeleteKeyIfEmpty(HKLM, 'Software\TurzxSensorBridge');
    end;
  end;
end;

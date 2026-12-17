# TurzxSensorBridge

**Custom hardware sensors for the TURZX theme editor**

## Why This Tool?

With TurzxPatcher, the TURZX editor worked great for the Lian Li display. The next goal: use sensor values from a water-cooled custom loop (water temperature, flow rate, water quality) as data sources in the theme editor.

A `HWiNFO.dll` was sitting in the TURZX directory — suggesting that all values HWiNFO reads should be available in the editor, at least with the HWiNFO Pro license for shared memory access. Unfortunately, that wasn't the case: only the built-in standard sensors were available, and the HWiNFO integration was useless for custom sensors.

Since the TurzxPatcher development had gone smoothly and decompilation provided deep insight into TURZX's data model, TurzxSensorBridge was born: it injects custom sensors directly into TURZX's internal data model — as if they had always been there.

## Screenshots

<table>
<tr>
<td><img src="assets/screenshots/sensorconfig.png" alt="TurzxSensorBridge SensorConfig window with sensor mappings, localization settings and Shelly Plug S Gen3 wall power status" width="640"></td>
<td><img src="assets/screenshots/custom-loop-theme.jpg" alt="Example custom-loop TURZX vertical theme with water temperature, flow, pump and SYSTEM/WALL power row" width="220"></td>
</tr>
</table>

*Left: SensorConfig with sensor mappings, localization and the Shelly Plug S Gen3 provider. Right: example custom-loop TURZX theme using bridged sensors (`SYSTEM/WALL` bound to `Sensor_Wall_Power`; the theme is an example setup and is not included in this repository or release).*

## Features

- **Custom sensors in the theme editor**: Aquacomputer (D5 Next, Quadro, highflow NEXT), motherboard fans, CPU/GPU sensors, and more — everything LibreHardwareMonitor reads becomes a data source
- **No third-party tools required**: Works without HWiNFO, AIDA64, or any other monitoring software — only needs LibreHardwareMonitor (bundled)
- **Configurable min/max per sensor**: Controls the fill range of bar and gauge widgets. `Rate = (value - min) / (max - min)`, clamped to 0–100%
- **Auto-default for percent sensors**: Sensors with `%` unit and no configured min/max automatically use 0–100
- **SensorConfig GUI**: Select sensors, assign aliases, set min/max — all through a graphical interface
- **Configurable localization**: Virtual time, day, and date sensors (`Locale Time`, `Locale Day`, `Locale Date`) with configurable culture and formats, configured in SensorConfig (`localization.json`) and applied live
- **Optional decimal places per sensor**: Per-sensor `Decimals` setting for compact values (e.g. one decimal for water temperature)
- **Derived sensors**: `Loop Delta T`, `CPU Delta Water`, `GPU Delta Water`, and `Captured Power` (sum of available CPU, GPU, and D5 Next pump/fan power readings)
- **Shelly Plug S Gen3 wall power**: optional local Shelly provider exposes `Wall Power` in watts; if no Shelly reading is available, PatchModule falls back to `Captured Power`
- **Units in TURZX style**: ° (temperature), R (RPM), W (power), V (voltage), % (load), L/h (flow)
- **Automatic start and stop**: SensorService starts with TURZX and is terminated when TURZX exits

## Requirements

- **Windows** (x64)
- **.NET Framework 4.8** (included with Windows 10/11)
- **[TurzxPatcher](https://github.com/breacasu/TurzxPatcher)** — TurzxSensorBridge is a plugin and only works when TURZX is launched via TurzxPatcher
- **TURZX** V4.2.1.3 or newer
- **Administrator privileges** — required for LibreHardwareMonitor's driver access

## Installation

### Option A: Installer (recommended)

1. Install [TurzxPatcher](https://github.com/breacasu/TurzxPatcher/releases) first using `TurzxPatcherSetup-*.exe`.
2. Download `TurzxSensorBridgeSetup-*.exe` from the [TurzxSensorBridge releases page](https://github.com/breacasu/TurzxSensorBridge/releases) and run it.

The TurzxSensorBridge installer:

- Auto-detects the existing TurzxPatcher/TURZX installation directory (or lets you browse for it)
- Validates that both `TURZX.exe` and `TurzxPatcher.exe` are present; if TurzxPatcher is missing, install it first
- Copies `PatchModule.dll`, `SensorService\`, and `SensorConfig\` into the appropriate locations
- Optionally creates a Start Menu shortcut for SensorConfig and launches it after installation

If you previously installed the old combined installer (`TurzxPatcher + TurzxSensorBridge`), uninstall it first before installing the separate TurzxPatcher and TurzxSensorBridge installers.

### Option B: Manual

1. Install [TurzxPatcher](https://github.com/breacasu/TurzxPatcher) in the TURZX directory.
2. Copy the contents of the `patches\` folder (PatchModule.dll, SensorService\, SensorConfig\) into the `patches\` folder next to `TURZX.exe`.
3. Run `SensorConfig.exe` as Administrator to configure your sensors.
4. Launch TURZX via TurzxPatcher as Administrator:
   - **With Lian Li 8.8" display**: `TurzxPatcher.exe` (default, applies A088 display patch + plugins)
   - **With a natively supported TURZX display**: `TurzxPatcher.exe --no-a088` (skips display patch, loads plugins only)

## Configuring Sensors

1. Run `SensorConfig.exe` as Administrator (otherwise not all sensors are detected).
2. **Left column**: All detected sensors from LibreHardwareMonitor. Use the search box to filter.
3. **Select a sensor**: The sensor name (e.g. "CPU Fan") is auto-filled as the alias — you can edit it.
4. **Add →**: Add the sensor to your active list.
5. **Set min/max**: Below the active list, enter min and max values per sensor to control the fill range of bar widgets.
6. **Save Configuration**: Saves to `%APPDATA%\TurzxSensorBridge\selected_sensors.json`.
7. Launch TURZX via TurzxPatcher — the sensors appear in the theme editor under "Data Source".

### Wall power from Shelly Plug S Gen3

- In SensorConfig, enable the **Wall Power (Shelly Plug S Gen3)** provider and enter the local host or IP address (for example `10.0.0.31` or `http://shellyplugsg3-xxxxxx.local`). The address is stored in `%APPDATA%\TurzxSensorBridge\shelly.json` and reloaded live.
- Click **Save Configuration**; the `Wall Power` mapping (unit `W`, device `Shelly Plug S Gen3`, defaults min `0`, max `500`, decimals `1`) is added automatically if it is missing. You can also click **Refresh** and add it manually; adjust min/max/decimals as needed.
- SensorService polls `http://<host>/rpc/Switch.GetStatus?id=0` and reads `apower`. The provider exposes `Wall Power` automatically even without a selected-sensor mapping. If the Shelly is disabled or unreachable, TurzxSensorBridge automatically provides a derived `Wall Power` fallback equal to `Captured Power`, so the theme row keeps working.

### Localization and decimal places

- **Localization** section in SensorConfig: choose culture (default `de-DE`), time format, day format (`ddd` short / `dddd` long), and date format for the virtual `Locale Time`, `Locale Day`, and `Locale Date` sensors. Settings are written to `%APPDATA%\TurzxSensorBridge\localization.json` and picked up live by PatchModule.
- **Decimals** field below the active mappings: optional decimal places per numeric sensor; leave empty for up to two decimals.

### When do you need min/max?

Only for bar and gauge widgets (Status Bar, Arch Bar, Dynamic Bar). Without min/max:
- **Percent sensors** (`%` unit): auto-default to 0–100
- **All others**: bar is not filled (stays at 50% default)

With min/max, e.g. water temperature 20–42°C at a current value of 28°C:
- `Rate = (28 - 20) / (42 - 20) = 0.36` → 36% bar fill

## Important Notes

- **Run as Administrator** — otherwise LibreHardwareMonitor detects fewer sensors (e.g. 212 instead of 391)
- **TurzxPatcher is required** — without it, sensors are not loaded into TURZX
- **Changes are picked up live** — `selected_sensors.json` is watched for changes, no restart needed

## Related Projects

- **[TurzxPatcher](https://github.com/breacasu/TurzxPatcher)** — TURZX patch loader and plugin host (required)
- **[TurzxThemeToolkit](https://github.com/breacasu/TurzxThemeToolkit)** — Extract images and element properties from .turtheme files
- **[TURZX](https://www.turzx.com/)** — Universal Screen Themes for Windows

## Version History

### v2.6.0 (current)
- **Shelly Plug S Gen3 provider**: optional local HTTP provider exposes `Wall Power` (`apower` from `Switch.GetStatus?id=0`) in SensorConfig and SensorService (`shelly.json`, live reload)
- **Automatic Wall Power mapping**: enabling the provider and saving adds the `Wall Power` mapping automatically; SensorService also emits `Wall Power` without a selected-sensor mapping
- **Wall power fallback**: PatchModule derives `Wall Power` from `Captured Power` when no Shelly reading is available
- **Theme support**: a theme can bind its `SYSTEM/WALL` power row to `Sensor_Wall_Power`; the README shows an example custom-loop theme (not included in this repository or release)
- **Documentation**: added SensorConfig and example custom-loop theme screenshots to the README and clarified that the example theme is not bundled with the release

### v2.5.1
- Standalone TurzxSensorBridge installer (`TurzxSensorBridgeSetup-*.exe`) released separately from TurzxPatcher
- Installer requires an existing TurzxPatcher installation, auto-detects its TURZX directory, and validates `TURZX.exe` and `TurzxPatcher.exe`
- Uninstaller removes only TurzxSensorBridge components (`PatchModule.dll`, `SensorService`, `SensorConfig`)
- Fixed SensorService and SensorConfig icon transparency (no more white corners)

### v2.5.0
- **Localized clock sensors**: Configurable `Locale Time`, `Locale Day`, and `Locale Date` sensors (culture and formats in SensorConfig, live-reloaded via `localization.json`)
- **Derived sensors**: `Loop Delta T`, `CPU Delta Water`, `GPU Delta Water`, and `Captured Power` (sum of available CPU, GPU, and D5 Next pump/fan power readings)
- **Per-sensor decimal places**: Optional `Decimals` field controls value formatting (e.g. one decimal for water temperature)
- **Updated application icons** with transparent corners

### v2.4.0
- Installer now includes display type selection (Lian Li 8.8" A088 vs natively supported display) — no CLI commands needed
- Desktop shortcut and autostart automatically use `--no-a088` flag when natively supported display is selected
- Documented `--no-a088` flag for manual installation

### v2.3.0
- **Configurable min/max per sensor** for bar/gauge widget fill (`Rate = (value - min) / (max - min)`)
- **Auto-default 0–100** for percent sensors without configured min/max
- **Fixed Rate overflow bug**: raw values (e.g. 25.0) were set directly as Rate instead of 0.25
- **SensorService auto-terminates** when TURZX exits
- **SensorConfig UI improvements**: alias auto-filled from sensor name, layout redesigned, min/max input fields added
- **More sensors detected**: all LibreHardwareMonitor categories enabled, null-value filter removed

### v2.2.0
- Sensors display units in TURZX style (°, R, W, V, %, L/h, µS)

### v2.0.0
- Switched from HWiNFO Shared Memory to LibreHardwareMonitor (independent of third-party tools)
- Fixed Data Source ComboBox visibility (AcceptDataList patch)
- Fixed crash on sensor selection (XPath-safe DataName, initialized M_Data fields)
- Fixed live value update in widgets
- Auto-start of SensorService from PatchModule

### v1.0.0
- Initial version (HWiNFO Shared Memory)

## License

MIT — see [LICENSE](LICENSE).

For technical details, architecture, IPC protocol, and build instructions see [TECHNICAL.md](TECHNICAL.md).

---

**Made with ❤️ by breacasu and AI**

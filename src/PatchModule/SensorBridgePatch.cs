using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using TurzxShared.Plugins;

namespace PatchModule
{
    public class SensorBridgePatch : ITurzxPatch
    {
        // Mutex name must match SensorService's own single-instance mutex
        // (see SensorService\Program.cs) so we can reliably detect whether
        // it is already running before trying to launch another copy.
        private const string SensorServiceMutexName = @"Global\TurzxSensorServiceActive";

        private DataSourceInjector? _injector;
        private PipeClient? _pipeClient;
        private AcceptListPatcher? _acceptListPatcher;
        private Process? _sensorServiceProcess;
        private readonly Dictionary<string, string> _aliasToLabel = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _formattedValueByDataName = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (double? min, double? max)> _minMaxByDataName = new(StringComparer.OrdinalIgnoreCase);
        private readonly object _stateLock = new();
        private readonly object _localeLock = new();
        private LocalizationConfigData _localization = new();
        private string _localeConfigPath = LocalizationConfigData.ConfigPath;
        private FileSystemWatcher? _localeWatcher;
        private Timer? _localeTimer;
        private bool _loggedLocaleError;

        public string Name => "TurzxSensorBridge";
        public int InterfaceVersion => 1;
        public string Author => "breacasu (breacasu@posteo.de)";
        public string Repository => "https://github.com/breacasu";

        public void Apply(Assembly turzxAssembly, string turzxDir)
        {
            try
            {
                EnsureSensorServiceRunning();

                _injector = new DataSourceInjector(turzxAssembly);
                if (!_injector.TryInitialize())
                {
                    Console.WriteLine($"[TurzxSensorBridge] Injector init failed: {_injector.InitializationError}");
                    return;
                }

                // The Theme Editor's "Data Source" ComboBox is populated from
                // the same M_Data collection that DataSourceInjector fills,
                // but filtered per-widget by GraphItem.AcceptDataList (a
                // hardcoded whitelist of sensor names built in each widget's
                // constructor). AcceptListPatcher periodically adds our
                // sensor aliases to that whitelist for every existing
                // GraphItem, found via the static Monitor.MonitorList field -
                // no WPF window/Application.Current lookup needed.
                _acceptListPatcher = new AcceptListPatcher(turzxAssembly);
                if (_acceptListPatcher.TryInitialize())
                {
                    _acceptListPatcher.StartPatching();
                }
                else
                {
                    Console.WriteLine($"[TurzxSensorBridge] AcceptListPatcher init failed: {_acceptListPatcher.InitializationError}");
                }

                _pipeClient = new PipeClient();
                _pipeClient.OnMessageReceived += OnPipeMessage;
                _pipeClient.OnConnected += OnPipeConnected;
                _pipeClient.Start();

                InitializeLocalization();

                Console.WriteLine("[TurzxSensorBridge] Started, waiting for SensorService data...");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TurzxSensorBridge] Initialization error: {ex.Message}");
            }
        }

        /// <summary>
        /// Auto-starts SensorService.exe if it isn't already running, so
        /// the user doesn't have to manually start two separate programs in
        /// the right order every time. SensorService.exe is expected to be
        /// deployed to a "SensorService" subfolder next to this
        /// PatchModule.dll (i.e. patches\SensorService\SensorService.exe),
        /// resolved relative to this assembly's own location so it works
        /// regardless of where TurzxPatcher/TURZX itself is installed.
        /// </summary>
        private void EnsureSensorServiceRunning()
        {
            try
            {
                bool alreadyRunning;
                using (var mutex = new Mutex(initiallyOwned: false, SensorServiceMutexName))
                {
                    // OpenExisting-style check: try to acquire without
                    // blocking; if another process holds it, WaitOne(0)
                    // returns false immediately and we must NOT release
                    // a mutex we don't own, so only release when we did
                    // acquire it.
                    try
                    {
                        alreadyRunning = !mutex.WaitOne(TimeSpan.Zero, false);
                        if (!alreadyRunning)
                            mutex.ReleaseMutex();
                    }
                    catch (System.Threading.AbandonedMutexException)
                    {
                        // Previous SensorService crashed and abandoned the mutex.
                        // We now own it — release so the new instance can acquire it.
                        mutex.ReleaseMutex();
                        alreadyRunning = false;
                    }
                }

                if (alreadyRunning)
                {
                    Console.WriteLine("[TurzxSensorBridge] SensorService already running, skipping auto-start");
                    return;
                }

                string pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".";
                string exePath = Path.Combine(pluginDir, "SensorService", "SensorService.exe");

                if (!File.Exists(exePath))
                {
                    Console.WriteLine("[TurzxSensorBridge] SensorService.exe not found at " + exePath + " - sensor values will be unavailable until it is started manually");
                    return;
                }

                Console.WriteLine("[TurzxSensorBridge] Auto-starting SensorService: " + exePath);
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = Path.GetDirectoryName(exePath),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                _sensorServiceProcess = Process.Start(psi);
                AppDomain.CurrentDomain.ProcessExit += (s, e) =>
                {
                    try
                    {
                        if (_sensorServiceProcess != null && !_sensorServiceProcess.HasExited)
                        {
                            _sensorServiceProcess.Kill();
                            Console.WriteLine("[TurzxSensorBridge] SensorService stopped on exit");
                        }
                    }
                    catch { }
                };
            }
            catch (Exception ex)
            {
                Console.WriteLine("[TurzxSensorBridge] EnsureSensorServiceRunning error: " + ex.Message);
            }
        }

        private void OnPipeConnected()
        {
            lock (_stateLock)
            {
                _aliasToLabel.Clear();
            }
            Console.WriteLine("[TurzxSensorBridge] SensorService connected, clearing stale sensors");
        }

        private void OnPipeMessage(string json)
        {
            try
            {
                var sensors = ParseSensorJson(json);
                AppendDerivedSensors(sensors);

                lock (_stateLock)
                {
                    foreach (var sensor in sensors)
                    {
                        _injector?.EnsureSensor(sensor.Alias, sensor.LabelOrig, sensor.DeviceName);
                        string unit = NormalizeUnit(sensor.Unit);
                        _injector?.UpdateSensorValue(sensor.Alias, sensor.Value, unit, sensor.Decimals);
                        _aliasToLabel[sensor.Alias] = sensor.LabelOrig;

                        // Keyed by the same sanitized DataName AcceptListPatcher
                        // uses to find graphItem.m_data - see
                        // PushLiveValueIfOurSensor for why this direct push is
                        // needed (TURZX's own update loop only refreshes a
                        // custom sensor's displayed value once, not every frame).
                        string dataName = DataSourceInjector.SanitizeForXPath(sensor.Alias);
                        _formattedValueByDataName[dataName] = DataSourceInjector.FormatNumber(sensor.Value, sensor.Decimals, unit);
                        _minMaxByDataName[dataName] = (sensor.Min, sensor.Max);
                    }
                }

                SyncPatcherMaps();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[TurzxSensorBridge] Parse error: {ex.Message}");
            }
        }

        /// <summary>
        /// AcceptDataList / DataSourceBox both key off M_Data.DataName
        /// (the sanitized, XPath-safe identifier), not our raw human-readable
        /// alias - see DataSourceInjector.SanitizeForXPath.
        /// </summary>
        private void SyncPatcherMaps()
        {
            if (_injector == null) return;

            Dictionary<string, string> formatted;
            Dictionary<string, (double? min, double? max)> minMax;
            lock (_stateLock)
            {
                formatted = new Dictionary<string, string>(_formattedValueByDataName, StringComparer.OrdinalIgnoreCase);
                minMax = new Dictionary<string, (double? min, double? max)>(_minMaxByDataName, StringComparer.OrdinalIgnoreCase);
            }

            var sensorObjects = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _injector.SensorObjectsByDataName)
                sensorObjects[kv.Key] = kv.Value;
            var displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _injector.DisplayNameByDataName)
                displayNames[kv.Key] = kv.Value;

            _acceptListPatcher?.SetAliases(sensorObjects.Keys);
            _acceptListPatcher?.SetSensorObjects(sensorObjects);
            _acceptListPatcher?.SetDisplayNames(displayNames);
            _acceptListPatcher?.SetFormattedValues(formatted);
            _acceptListPatcher?.SetMinMax(minMax);
        }

        /// <summary>
        /// Adds virtual derived sensors to the current sensor snapshot. Loop
        /// Delta T prefers the radiator inlet/outlet sensors (Mo-Ra) and falls
        /// back to the two water temperature sensors if the radiator sensors
        /// are not currently configured or unavailable.
        /// </summary>
        private static void AppendDerivedSensors(List<SensorEntry> sensors)
        {
            // Loop Delta T: prefer radiator inlet/outlet (Mo-Ra), fall back to the two water temp sensors.
            SensorEntry? inlet = FindSensor(sensors, "Mo-Ra Inlet");
            SensorEntry? outlet = FindSensor(sensors, "Mo-Ra Outlet");
            if (inlet == null || outlet == null)
            {
                inlet = FindSensor(sensors, "Highflow Water Temp");
                outlet = FindSensor(sensors, "D5 Next Water Temp");
            }
            if (inlet != null && outlet != null)
            {
                double delta = Math.Abs(inlet.Value.Value - outlet.Value.Value);
                sensors.Add(new SensorEntry
                {
                    Alias = "Loop Delta T",
                    LabelOrig = "Delta T",
                    DeviceName = "TurzxSensorBridge",
                    Value = delta,
                    Unit = "K",
                    Min = 0,
                    Max = 10,
                    Decimals = 1
                });
            }

            // Water reference temperature for block deltas.
            SensorEntry? water = FindSensor(sensors, "Highflow Water Temp")
                ?? FindSensor(sensors, "D5 Next Water Temp")
                ?? FindSensor(sensors, "Mo-Ra Outlet")
                ?? FindSensor(sensors, "Mo-Ra Inlet");

            if (water != null)
            {
                SensorEntry? cpuTemp = FindSensor(sensors, "CPU Temp");
                if (cpuTemp != null)
                {
                    double cpuDelta = Math.Max(0.0, cpuTemp.Value.Value - water.Value.Value);
                    sensors.Add(new SensorEntry
                    {
                        Alias = "CPU Delta Water",
                        LabelOrig = "CPU Delta Water",
                        DeviceName = "TurzxSensorBridge",
                        Value = cpuDelta,
                        Unit = "K",
                        Min = 0,
                        Max = 45,
                        Decimals = 0
                    });
                }

                SensorEntry? gpuHotspot = FindSensor(sensors, "GPU Hotspot");
                if (gpuHotspot == null)
                    gpuHotspot = FindSensor(sensors, "GPU Temp");
                if (gpuHotspot != null)
                {
                    double gpuDelta = Math.Max(0.0, gpuHotspot.Value.Value - water.Value.Value);
                    sensors.Add(new SensorEntry
                    {
                        Alias = "GPU Delta Water",
                        LabelOrig = "GPU Delta Water",
                        DeviceName = "TurzxSensorBridge",
                        Value = gpuDelta,
                        Unit = "K",
                        Min = 0,
                        Max = 35,
                        Decimals = 0
                    });
                }
            }

            // Captured Power: sum of all currently available electrical power consumers.
            double captured = 0.0;
            bool anyConsumer = false;
            string[] consumerAliases = { "5950X Package W", "GPU Package W", "D5 Next Pump Power", "D5 Next Fan Power" };
            foreach (var alias in consumerAliases)
            {
                SensorEntry? consumer = FindSensor(sensors, alias);
                if (consumer != null)
                {
                    captured += consumer.Value.Value;
                    anyConsumer = true;
                }
            }
            if (anyConsumer)
            {
                sensors.Add(new SensorEntry
                {
                    Alias = "Captured Power",
                    LabelOrig = "Captured Power",
                    DeviceName = "TurzxSensorBridge",
                    Value = captured,
                    Unit = "W",
                    Min = 0,
                    Max = 500,
                    Decimals = 0
                });
            }

            // Wall Power fallback: the Shelly provider sends "Wall Power" when
            // configured and reachable. Without it, reuse the captured power
            // sum so the SYSTEM/WALL row keeps showing a live value.
            if (anyConsumer && FindSensor(sensors, "Wall Power") == null)
            {
                sensors.Add(new SensorEntry
                {
                    Alias = "Wall Power",
                    LabelOrig = "Wall Power",
                    DeviceName = "TurzxSensorBridge",
                    Value = captured,
                    Unit = "W",
                    Min = 0,
                    Max = 500,
                    Decimals = 0
                });
            }
        }

        private static SensorEntry? FindSensor(List<SensorEntry> sensors, string alias)
        {
            foreach (var sensor in sensors)
            {
                if (string.Equals(sensor.Alias, alias, StringComparison.OrdinalIgnoreCase))
                    return sensor;
            }
            return null;
        }

        private void InitializeLocalization()
        {
            try
            {
                Directory.CreateDirectory(LocalizationConfigData.ConfigDir);
                _localeConfigPath = LocalizationConfigData.ConfigPath;
                if (!File.Exists(_localeConfigPath))
                {
                    new LocalizationConfigData().Save(_localeConfigPath);
                    Console.WriteLine("[TurzxSensorBridge] Created default localization config: " + _localeConfigPath);
                }
                ReloadLocalizationConfig();

                try
                {
                    _localeWatcher = new FileSystemWatcher(LocalizationConfigData.ConfigDir, "localization.json")
                    {
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size
                    };
                    FileSystemEventHandler handler = (s, e) =>
                    {
                        try
                        {
                            Thread.Sleep(150);
                            ReloadLocalizationConfig();
                        }
                        catch { }
                    };
                    _localeWatcher.Changed += handler;
                    _localeWatcher.Created += handler;
                    _localeWatcher.EnableRaisingEvents = true;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[TurzxSensorBridge] Localization watcher error: " + ex.Message);
                }

                _localeTimer = new Timer(OnLocaleTick, null, 0, 500);
                Console.WriteLine("[TurzxSensorBridge] Localization clock service started (Sensor_Locale_Time/Day/Date)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[TurzxSensorBridge] Localization init error: " + ex.Message);
            }
        }

        private void ReloadLocalizationConfig()
        {
            try
            {
                var loaded = LocalizationConfigData.Load(_localeConfigPath);
                lock (_localeLock)
                {
                    _localization = loaded;
                }
                Console.WriteLine($"[TurzxSensorBridge] Localization config: enabled={loaded.Enabled}, culture={loaded.Culture}, time={loaded.TimeFormat}, day={loaded.DayFormat}, date={loaded.DateFormat}");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[TurzxSensorBridge] Localization config reload error: " + ex.Message);
            }
        }

        private void OnLocaleTick(object? state)
        {
            try
            {
                LocalizationConfigData cfg;
                lock (_localeLock)
                {
                    cfg = _localization;
                }
                if (!cfg.Enabled || _injector == null) return;
                // Do not touch TURZX's static M_Data collections while the host is still
                // initializing hardware/theme; wait until at least one monitor exists.
                if (_acceptListPatcher != null && _acceptListPatcher.IsInitialized && !_acceptListPatcher.HasActiveMonitor) return;

                CultureInfo culture;
                try
                {
                    culture = string.IsNullOrWhiteSpace(cfg.Culture) || cfg.Culture.Equals("System", StringComparison.OrdinalIgnoreCase)
                        ? CultureInfo.CurrentCulture
                        : CultureInfo.GetCultureInfo(cfg.Culture.Trim());
                }
                catch
                {
                    culture = CultureInfo.GetCultureInfo("de-DE");
                }

                DateTime now = DateTime.Now;
                string time = SafeFormat(now, cfg.TimeFormat, "HH:mm", culture);
                string day = SafeFormat(now, cfg.DayFormat, "ddd", culture);
                string date = SafeFormat(now, cfg.DateFormat, "dd.MM.yyyy", culture);

                var entries = new[]
                {
                    new { Alias = "Locale Time", Label = "Time", Text = time },
                    new { Alias = "Locale Day", Label = "Day", Text = day },
                    new { Alias = "Locale Date", Label = "Date", Text = date }
                };

                lock (_stateLock)
                {
                    foreach (var entry in entries)
                    {
                        _injector.EnsureSensor(entry.Alias, entry.Label, "TurzxSensorBridge");
                        _injector.UpdateSensorTextValue(entry.Alias, entry.Text);
                        string dataName = DataSourceInjector.SanitizeForXPath(entry.Alias);
                        _aliasToLabel[entry.Alias] = entry.Label;
                        _formattedValueByDataName[dataName] = entry.Text;
                        if (!_minMaxByDataName.ContainsKey(dataName))
                            _minMaxByDataName[dataName] = (null, null);
                    }
                }

                SyncPatcherMaps();
            }
            catch (Exception ex)
            {
                if (!_loggedLocaleError)
                {
                    _loggedLocaleError = true;
                    Console.WriteLine("[TurzxSensorBridge] Locale clock error: " + ex.Message);
                }
            }
        }

        private static string SafeFormat(DateTime value, string format, string fallbackFormat, CultureInfo culture)
        {
            try
            {
                return value.ToString(string.IsNullOrWhiteSpace(format) ? fallbackFormat : format, culture);
            }
            catch
            {
                return value.ToString(fallbackFormat, culture);
            }
        }

        private static List<SensorEntry> ParseSensorJson(string json)
        {
            var result = new List<SensorEntry>();

            int sensorsIdx = json.IndexOf("\"sensors\"");
            if (sensorsIdx < 0) return result;

            int arrStart = json.IndexOf('[', sensorsIdx);
            int arrEnd = json.LastIndexOf(']');
            if (arrStart < 0 || arrEnd < 0 || arrEnd <= arrStart) return result;

            string arr = json.Substring(arrStart, arrEnd - arrStart + 1);
            int pos = 0;

            while (pos < arr.Length)
            {
                int objStart = arr.IndexOf('{', pos);
                if (objStart < 0) break;
                int objEnd = arr.IndexOf('}', objStart);
                if (objEnd < 0) break;

                string inner = arr.Substring(objStart + 1, objEnd - objStart - 1);
                double? decimalsValue = ExtractJsonNumberOrNull(inner, "decimals");
                var entry = new SensorEntry
                {
                    Alias = ExtractJsonValue(inner, "alias"),
                    LabelOrig = ExtractJsonValue(inner, "labelOrig"),
                    DeviceName = ExtractJsonValue(inner, "deviceName"),
                    Value = ExtractJsonNumber(inner, "value"),
                    Unit = ExtractJsonValue(inner, "unit"),
                    Min = ExtractJsonNumberOrNull(inner, "min"),
                    Max = ExtractJsonNumberOrNull(inner, "max"),
                    Decimals = decimalsValue.HasValue ? (int?)Math.Round(decimalsValue.Value) : null
                };

                if (!string.IsNullOrEmpty(entry.Alias) && !string.IsNullOrEmpty(entry.LabelOrig))
                {
                    result.Add(entry);
                }

                pos = objEnd + 1;
            }

            return result;
        }

        private static string NormalizeUnit(string lhmUnit)
        {
            if (string.IsNullOrEmpty(lhmUnit)) return "";
            switch (lhmUnit.Trim())
            {
                case "°C": return "°";
                case "RPM": return "R";
                case "W":   return "W";
                case "V":   return "V";
                case "%":   return "%";
                case "L/h": return "L/h";
                case "uS/cm": return "µS";
                default: return lhmUnit;
            }
        }

        private static string ExtractJsonValue(string json, string key)
        {
            int keyIdx = FindJsonKey(json, key);
            if (keyIdx < 0) return string.Empty;

            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return string.Empty;

            int valStart = json.IndexOf('"', colonIdx);
            if (valStart < 0) return string.Empty;

            int valEnd = json.IndexOf('"', valStart + 1);
            if (valEnd < 0) return string.Empty;

            return json.Substring(valStart + 1, valEnd - valStart - 1);
        }

        private static int FindJsonKey(string json, string key)
        {
            int idx = json.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
            return idx;
        }

        private static double ExtractJsonNumber(string json, string key)
        {
            int keyIdx = FindJsonKey(json, key);
            if (keyIdx < 0) return 0;

            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return 0;

            int valStart = colonIdx + 1;
            while (valStart < json.Length && json[valStart] == ' ') valStart++;

            int valEnd = valStart;
            while (valEnd < json.Length && (char.IsDigit(json[valEnd]) || json[valEnd] == '.' || json[valEnd] == '-' || json[valEnd] == 'e' || json[valEnd] == 'E' || json[valEnd] == '+'))
                valEnd++;

            if (valEnd <= valStart) return 0;
            string numStr = json.Substring(valStart, valEnd - valStart);

            if (double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out double result))
                return result;

            return 0;
        }

        private static double? ExtractJsonNumberOrNull(string json, string key)
        {
            int keyIdx = FindJsonKey(json, key);
            if (keyIdx < 0) return null;
            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return null;
            int valStart = colonIdx + 1;
            while (valStart < json.Length && (json[valStart] == ' ' || json[valStart] == '\t')) valStart++;
            if (valStart >= json.Length) return null;
            if (json[valStart] == 'n') return null;
            int valEnd = valStart;
            while (valEnd < json.Length && (char.IsDigit(json[valEnd]) || json[valEnd] == '.' || json[valEnd] == '-' || json[valEnd] == '+' || json[valEnd] == 'e' || json[valEnd] == 'E'))
                valEnd++;
            if (valEnd == valStart) return null;
            if (double.TryParse(json.Substring(valStart, valEnd - valStart), NumberStyles.Any, CultureInfo.InvariantCulture, out double result))
                return result;
            return null;
        }

        private static bool ExtractJsonBool(string json, string key, bool fallback)
        {
            int keyIdx = FindJsonKey(json, key);
            if (keyIdx < 0) return fallback;
            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return fallback;
            int valStart = colonIdx + 1;
            while (valStart < json.Length && char.IsWhiteSpace(json[valStart])) valStart++;
            if (valStart + 4 <= json.Length && string.Compare(json, valStart, "true", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
                return true;
            if (valStart + 5 <= json.Length && string.Compare(json, valStart, "false", 0, 5, StringComparison.OrdinalIgnoreCase) == 0)
                return false;
            return fallback;
        }

        private struct SensorEntry
        {
            public string Alias;
            public string LabelOrig;
            public string DeviceName;
            public double Value;
            public string Unit;
            public double? Min;
            public double? Max;
            public int? Decimals;
        }

        private sealed class LocalizationConfigData
        {
            public bool Enabled = true;
            public string Culture = "de-DE";
            public string TimeFormat = "HH:mm";
            public string DayFormat = "ddd";
            public string DateFormat = "dd.MM.yyyy";

            public static string ConfigDir => Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "TurzxSensorBridge");

            public static string ConfigPath => Path.Combine(ConfigDir, "localization.json");

            public static LocalizationConfigData Load(string path)
            {
                var cfg = new LocalizationConfigData();
                try
                {
                    if (!File.Exists(path)) return cfg;
                    string json = File.ReadAllText(path);
                    cfg.Enabled = ExtractJsonBool(json, "enabled", cfg.Enabled);
                    cfg.Culture = ExtractJsonValue(json, "culture") ?? cfg.Culture;
                    string time = ExtractJsonValue(json, "timeFormat");
                    string day = ExtractJsonValue(json, "dayFormat");
                    string date = ExtractJsonValue(json, "dateFormat");
                    if (!string.IsNullOrWhiteSpace(time)) cfg.TimeFormat = time;
                    if (!string.IsNullOrWhiteSpace(day)) cfg.DayFormat = day;
                    if (!string.IsNullOrWhiteSpace(date)) cfg.DateFormat = date;
                }
                catch { }
                return cfg;
            }

            public void Save(string path)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ConfigDir);
                string json =
                    "{\n" +
                    "  \"enabled\": " + (Enabled ? "true" : "false") + ",\n" +
                    "  \"culture\": \"" + Escape(Culture) + "\",\n" +
                    "  \"timeFormat\": \"" + Escape(TimeFormat) + "\",\n" +
                    "  \"dayFormat\": \"" + Escape(DayFormat) + "\",\n" +
                    "  \"dateFormat\": \"" + Escape(DateFormat) + "\"\n" +
                    "}\n";
                File.WriteAllText(path, json);
            }

            private static string Escape(string value)
            {
                return (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
            }
        }
    }
}

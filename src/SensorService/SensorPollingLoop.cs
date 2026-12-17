using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LibreHwAccess;
using TurzxSensorBridge.Shared;

namespace SensorService
{
    public class SensorPollingLoop
    {
        // LibreHardwareMonitor reads sensors directly via its own driver,
        // independent of any third-party monitoring tool's UI state.
        // Switched from HwInfoAccess (HWiNFO Shared Memory) because HWiNFO
        // only actively updates its shared memory while its own sensor
        // window is open/visible - if the user runs HWiNFO minimized to the
        // tray (a common setup), every sensor value freezes at 0. This
        // affects HWiNFO users; AIDA64 has a similar dependency on its own
        // UI. LibreHardwareMonitor has no such requirement and works
        // whether or not any other monitoring tool is even installed,
        // making this the most broadly compatible approach for users
        // regardless of which monitoring tool (or none) they otherwise use.
        private readonly LibreHwReader _reader = new();
        private readonly ShellyProvider _shellyProvider = new();
        private readonly object _shellyLock = new();
        private readonly string _shellyConfigPath;
        private string _configPath;
        private List<SelectedSensorEntry> _selectedSensors = new();
        private FileSystemWatcher? _watcher;
        private FileSystemWatcher? _shellyWatcher;
        private ShellyConfig _shellyConfig = new();
        private string _lastShellyError = string.Empty;

        public SensorPollingLoop(string configPath)
        {
            _configPath = configPath;
            _shellyConfigPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "shelly.json");
        }

        public void Start()
        {
            LoadConfig();
            LoadShellyConfig();
            SetupFileWatcher();
            SetupShellyWatcher();
        }

        public string BuildCurrentSensorJson()
        {
            bool lhmAvailable = _reader.IsAvailable();
            var allSensors = new List<LibreSensorReading>();
            if (lhmAvailable)
            {
                allSensors.AddRange(_reader.ReadAllSensors());
            }

            ShellyConfig shellyConfig;
            lock (_shellyLock)
            {
                shellyConfig = _shellyConfig.Clone();
            }

            List<LibreSensorReading>? shellySensors = null;
            if (shellyConfig.Enabled && !string.IsNullOrWhiteSpace(shellyConfig.Host))
            {
                shellySensors = _shellyProvider.ReadSensors(shellyConfig);
                if (shellySensors.Count > 0)
                    allSensors.AddRange(shellySensors);
                LogShellyError(_shellyProvider.LastError);
            }
            else
            {
                LogShellyError(string.Empty);
            }

            if (!lhmAvailable && allSensors.Count == 0)
            {
                return BuildEmptyJson(isStale: true);
            }

            var entries = new List<string>();
            bool shellyWallPowerMapped = false;

            foreach (var selected in _selectedSensors)
            {
                // LibreHardwareMonitor often exposes multiple sensors with
                // the identical label under the same device (e.g. Aqua
                // Computer Quadro's "Fan #1" exists once each as Voltage,
                // Current, Power, AND Fan/RPM). Matching on DeviceName +
                // LabelOrig alone is ambiguous, so ReadingType is required
                // when present in the config to pick the correct one.
                var match = allSensors.FirstOrDefault(s =>
                    s.LabelOrig == selected.LabelOrig &&
                    s.DeviceName == selected.DeviceName &&
                    (string.IsNullOrEmpty(selected.ReadingType) || s.ReadingType == selected.ReadingType));

                if (match == null)
                    continue;

                if (IsShellyWallPower(match))
                    shellyWallPowerMapped = true;

                entries.Add(BuildSensorEntryJson(selected, match));
            }

            // The primary Shelly feature should work as soon as the provider
            // is enabled with a host, without requiring the user to also add
            // a mapping manually. If no selected mapping covers Wall Power,
            // expose the Shelly reading under the canonical "Wall Power"
            // alias; an explicit mapping still overrides min/max/decimals.
            if (!shellyWallPowerMapped && shellySensors != null)
            {
                var wallPower = shellySensors.FirstOrDefault(IsShellyWallPower);
                if (wallPower != null)
                {
                    var defaultMapping = new SelectedSensorEntry
                    {
                        Alias = ShellyProvider.WallPowerLabel,
                        LabelOrig = ShellyProvider.WallPowerLabel,
                        DeviceName = ShellyProvider.DeviceName,
                        ReadingType = ShellyProvider.WallPowerReadingType,
                        Min = 0,
                        Max = 500,
                        Decimals = 1
                    };
                    entries.Add(BuildSensorEntryJson(defaultMapping, wallPower));
                }
            }

            string timestamp = DateTime.UtcNow.ToString("O");
            return $"{{\"timestamp\":\"{timestamp}\",\"sensors\":[{string.Join(",", entries)}]}}";
        }

        private static bool IsShellyWallPower(LibreSensorReading sensor)
        {
            return sensor.DeviceName == ShellyProvider.DeviceName &&
                   sensor.LabelOrig == ShellyProvider.WallPowerLabel &&
                   sensor.ReadingType == ShellyProvider.WallPowerReadingType;
        }

        private static string BuildSensorEntryJson(SelectedSensorEntry selected, LibreSensorReading match)
        {
            return $"{{\"alias\":\"{EscapeJson(selected.Alias)}\"," +
                $"\"labelOrig\":\"{EscapeJson(match.LabelOrig)}\"," +
                $"\"labelUser\":\"{EscapeJson(match.LabelUser)}\"," +
                $"\"deviceName\":\"{EscapeJson(match.DeviceName)}\"," +
                $"\"value\":{match.Value.ToString(CultureInfo.InvariantCulture)}," +
                $"\"unit\":\"{EscapeJson(match.Unit)}\"," +
                $"\"readingType\":\"{match.ReadingType}\"," +
                (selected.Min.HasValue ? $"\"min\":{selected.Min.Value.ToString(CultureInfo.InvariantCulture)}," : "") +
                (selected.Max.HasValue ? $"\"max\":{selected.Max.Value.ToString(CultureInfo.InvariantCulture)}," : "") +
                (selected.Decimals.HasValue ? $"\"decimals\":{selected.Decimals.Value}," : "") +
                $"\"isStale\":false}}";
        }

        private string BuildEmptyJson(bool isStale)
        {
            string timestamp = DateTime.UtcNow.ToString("O");
            return $"{{\"timestamp\":\"{timestamp}\",\"sensors\":[],\"isStale\":{(isStale ? "true" : "false")}}}";
        }

        private void LoadConfig()
        {
            try
            {
                if (!File.Exists(_configPath))
                {
                    _selectedSensors = new List<SelectedSensorEntry>();
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Config not found: {_configPath}");
                    return;
                }

                string json = File.ReadAllText(_configPath);
                _selectedSensors = ParseConfig(json);
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Loaded {_selectedSensors.Count} sensor(s) from config");
            }
            catch (Exception ex)
            {
                _selectedSensors = new List<SelectedSensorEntry>();
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Error reading config: {ex.Message}");
            }
        }

        private void SetupFileWatcher()
        {
            string dir = Path.GetDirectoryName(_configPath) ?? ".";
            _watcher = new FileSystemWatcher(dir, "selected_sensors.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime
            };
            _watcher.Changed += (s, e) =>
            {
                Thread.Sleep(200);
                LoadConfig();
            };
            _watcher.EnableRaisingEvents = true;
        }

        private void SetupShellyWatcher()
        {
            try
            {
                string dir = Path.GetDirectoryName(_shellyConfigPath) ?? ".";
                _shellyWatcher = new FileSystemWatcher(dir, "shelly.json")
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size
                };
                FileSystemEventHandler handler = (s, e) =>
                {
                    Thread.Sleep(150);
                    LoadShellyConfig();
                };
                _shellyWatcher.Changed += handler;
                _shellyWatcher.Created += handler;
                _shellyWatcher.EnableRaisingEvents = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Shelly config watcher error: {ex.Message}");
            }
        }

        private void LoadShellyConfig()
        {
            try
            {
                var loaded = ShellyConfig.Load(_shellyConfigPath);
                lock (_shellyLock)
                {
                    _shellyConfig = loaded;
                }
                if (loaded.Enabled && !string.IsNullOrWhiteSpace(loaded.Host))
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Shelly provider enabled: {loaded.Host}");
                else
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Shelly provider disabled");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Error reading Shelly config: {ex.Message}");
            }
        }

        private void LogShellyError(string error)
        {
            if (string.Equals(_lastShellyError, error, StringComparison.Ordinal))
                return;
            if (string.IsNullOrEmpty(error) && string.IsNullOrEmpty(_lastShellyError))
                return;

            _lastShellyError = error;
            if (string.IsNullOrEmpty(error))
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Shelly connection OK");
            else
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Shelly error: {error}");
        }

        private static List<SelectedSensorEntry> ParseConfig(string json)
        {
            var result = new List<SelectedSensorEntry>();
            int idx = json.IndexOf("\"selectedSensors\"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return result;

            int arrStart = json.IndexOf('[', idx);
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

                string obj = arr.Substring(objStart, objEnd - objStart + 1);
                string alias = ExtractJsonString(obj, "alias");
                string labelOrig = ExtractJsonString(obj, "labelOrig");
                string deviceName = ExtractJsonString(obj, "deviceName");
                string readingType = ExtractJsonString(obj, "readingType");
                double? min = ExtractJsonNumberOrNull(obj, "min");
                double? max = ExtractJsonNumberOrNull(obj, "max");
                double? decimalsValue = ExtractJsonNumberOrNull(obj, "decimals");
                int? decimals = decimalsValue.HasValue ? (int?)Math.Round(decimalsValue.Value) : null;

                if (!string.IsNullOrEmpty(alias) && !string.IsNullOrEmpty(labelOrig))
                {
                    result.Add(new SelectedSensorEntry { Alias = alias, LabelOrig = labelOrig, DeviceName = deviceName ?? "", ReadingType = readingType ?? "", Min = min, Max = max, Decimals = decimals });
                }

                pos = objEnd + 1;
            }

            return result;
        }

        private static string ExtractJsonString(string json, string key)
        {
            int keyIdx = json.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
            if (keyIdx < 0) return string.Empty;

            int colonIdx = json.IndexOf(':', keyIdx + key.Length + 2);
            if (colonIdx < 0) return string.Empty;

            int valStart = json.IndexOf('"', colonIdx);
            if (valStart < 0) return string.Empty;

            int valEnd = json.IndexOf('"', valStart + 1);
            if (valEnd < 0) return string.Empty;

            return json.Substring(valStart + 1, valEnd - valStart - 1);
        }

        private static double? ExtractJsonNumberOrNull(string json, string key)
        {
            int keyIdx = json.IndexOf($"\"{key}\"", StringComparison.OrdinalIgnoreCase);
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

        private static string EscapeJson(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t");
        }
    }

    public class SelectedSensorEntry
    {
        public string Alias { get; set; } = string.Empty;
        public string LabelOrig { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string ReadingType { get; set; } = string.Empty;
        public double? Min { get; set; }
        public double? Max { get; set; }
        public int? Decimals { get; set; }
    }
}

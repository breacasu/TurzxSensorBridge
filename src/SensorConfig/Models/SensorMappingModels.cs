using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using LibreHwAccess;
using Newtonsoft.Json;

namespace SensorConfig.Models
{
    public class SelectedSensorModel : INotifyPropertyChanged
    {
        private string _alias = string.Empty;
        public string Alias
        {
            get => _alias;
            set { _alias = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayText)); }
        }

        public string LabelOrig { get; set; } = string.Empty;
        public string DeviceName { get; set; } = string.Empty;
        public string ReadingType { get; set; } = string.Empty;

        public double? Min { get; set; }
        public double? Max { get; set; }
        public int? Decimals { get; set; }

        private double _currentValue;
        public double CurrentValue
        {
            get => _currentValue;
            set { _currentValue = value; OnPropertyChanged(); OnPropertyChanged(nameof(DisplayText)); }
        }

        public string Unit { get; set; } = string.Empty;

        [JsonIgnore]
        public string DisplayText => $"{Alias}  ({DeviceName} / {LabelOrig})";

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class SensorConfigRoot
    {
        [JsonProperty("selectedSensors")]
        public ObservableCollection<SelectedSensorModel> SelectedSensors { get; set; } = new();
    }

    public static class SensorMappingConfig
    {
        public static string DefaultConfigDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "TurzxSensorBridge");
            }
        }

        public static string DefaultConfigPath => Path.Combine(DefaultConfigDir, "selected_sensors.json");

        public static void Save(ObservableCollection<SelectedSensorModel> sensors, string path)
        {
            string dir = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);

            var root = new SensorConfigRoot { SelectedSensors = sensors };
            string json = JsonConvert.SerializeObject(root, Formatting.Indented);
            File.WriteAllText(path, json);
        }

        public static ObservableCollection<SelectedSensorModel> Load(string path)
        {
            if (!File.Exists(path))
                return new ObservableCollection<SelectedSensorModel>();

            string json = File.ReadAllText(path);
            var root = JsonConvert.DeserializeObject<SensorConfigRoot>(json);
            return root?.SelectedSensors ?? new ObservableCollection<SelectedSensorModel>();
        }
    }

    public class LocalizationSettings
    {
        [JsonProperty("enabled")]
        public bool Enabled { get; set; } = true;

        [JsonProperty("culture")]
        public string Culture { get; set; } = "de-DE";

        [JsonProperty("timeFormat")]
        public string TimeFormat { get; set; } = "HH:mm";

        [JsonProperty("dayFormat")]
        public string DayFormat { get; set; } = "ddd";

        [JsonProperty("dateFormat")]
        public string DateFormat { get; set; } = "dd.MM.yyyy";

        [JsonIgnore]
        public static string DefaultConfigPath =>
            Path.Combine(SensorMappingConfig.DefaultConfigDir, "localization.json");

        public static LocalizationSettings Load(string path)
        {
            if (!File.Exists(path))
                return new LocalizationSettings();

            try
            {
                string json = File.ReadAllText(path);
                return JsonConvert.DeserializeObject<LocalizationSettings>(json) ?? new LocalizationSettings();
            }
            catch
            {
                return new LocalizationSettings();
            }
        }

        public void Save(string path)
        {
            string dir = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
        }

        public CultureInfo ResolveCulture()
        {
            if (string.IsNullOrWhiteSpace(Culture) || Culture.Equals("System", StringComparison.OrdinalIgnoreCase))
                return CultureInfo.CurrentCulture;
            return CultureInfo.GetCultureInfo(Culture.Trim());
        }

        public string GetPreview()
        {
            try
            {
                var culture = ResolveCulture();
                DateTime now = DateTime.Now;
                string time = now.ToString(string.IsNullOrWhiteSpace(TimeFormat) ? "HH:mm" : TimeFormat, culture);
                string day = now.ToString(string.IsNullOrWhiteSpace(DayFormat) ? "ddd" : DayFormat, culture);
                string date = now.ToString(string.IsNullOrWhiteSpace(DateFormat) ? "dd.MM.yyyy" : DateFormat, culture);
                return $"{time}  ·  {day}  ·  {date}";
            }
            catch (Exception ex)
            {
                return "Invalid format: " + ex.Message;
            }
        }
    }
}

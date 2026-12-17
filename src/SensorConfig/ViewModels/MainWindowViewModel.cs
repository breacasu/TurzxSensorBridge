using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using LibreHwAccess;
using SensorConfig.Models;
using TurzxSensorBridge.Shared;

namespace SensorConfig.ViewModels
{
    public class MainWindowViewModel : INotifyPropertyChanged
    {
        private readonly LibreHwReader _reader = new();
        private readonly ShellyProvider _shellyProvider = new();
        private ShellyConfig _shellyConfig = new();
        private string _shellyStatus = "Disabled";
        private ObservableCollection<LibreSensorReading> _availableSensors = new();
        private ObservableCollection<SelectedSensorModel> _selectedSensors = new();
        private LibreSensorReading? _selectedAvailableSensor;
        private SelectedSensorModel? _selectedMapping;
        private string _aliasInput = string.Empty;
        private string _searchText = string.Empty;
        private string _statusMessage = string.Empty;
        private bool _isAvailable;
        private ObservableCollection<LibreSensorReading> _filteredSensors = new();
        private System.Timers.Timer? _refreshTimer;
        private LocalizationSettings _localization = new();
        private string _localizationPreview = string.Empty;

        public MainWindowViewModel()
        {
            RefreshCommand = new RelayCommand(Refresh);
            SaveCommand = new RelayCommand(Save);
            AddMappingCommand = new RelayCommand(AddMapping, () => SelectedAvailableSensor != null && !string.IsNullOrWhiteSpace(AliasInput));
            RemoveMappingCommand = new RelayCommand(RemoveMapping, () => SelectedMapping != null);

            CultureOptions = new ObservableCollection<string> { "de-DE", "en-US", "en-GB", "fr-FR", "es-ES", "it-IT", "nl-NL", "pl-PL", "System" };
            TimeFormatOptions = new ObservableCollection<string> { "HH:mm", "HH:mm:ss", "H:mm", "hh:mm tt" };
            DayFormatOptions = new ObservableCollection<string> { "ddd", "dddd" };
            DateFormatOptions = new ObservableCollection<string> { "dd.MM.yyyy", "dddd, d. MMMM yyyy", "yyyy-MM-dd", "dd/MM/yyyy", "MM/dd/yyyy" };

            LoadConfig();
            LoadLocalization();
            LoadShelly();
            Refresh();
            StartAutoRefresh();
        }

        public ObservableCollection<string> CultureOptions { get; }
        public ObservableCollection<string> TimeFormatOptions { get; }
        public ObservableCollection<string> DayFormatOptions { get; }
        public ObservableCollection<string> DateFormatOptions { get; }

        public bool LocalizationEnabled
        {
            get => _localization.Enabled;
            set { _localization.Enabled = value; OnPropertyChanged(); UpdateLocalizationPreview(); }
        }

        public string LocalizationCulture
        {
            get => _localization.Culture;
            set { _localization.Culture = value; OnPropertyChanged(); UpdateLocalizationPreview(); }
        }

        public string LocalizationTimeFormat
        {
            get => _localization.TimeFormat;
            set { _localization.TimeFormat = value; OnPropertyChanged(); UpdateLocalizationPreview(); }
        }

        public string LocalizationDayFormat
        {
            get => _localization.DayFormat;
            set { _localization.DayFormat = value; OnPropertyChanged(); UpdateLocalizationPreview(); }
        }

        public string LocalizationDateFormat
        {
            get => _localization.DateFormat;
            set { _localization.DateFormat = value; OnPropertyChanged(); UpdateLocalizationPreview(); }
        }

        public string LocalizationPreview
        {
            get => _localizationPreview;
            set { _localizationPreview = value; OnPropertyChanged(); }
        }

        public bool ShellyEnabled
        {
            get => _shellyConfig.Enabled;
            set
            {
                if (_shellyConfig.Enabled == value) return;
                _shellyConfig.Enabled = value;
                OnPropertyChanged();
            }
        }

        public string ShellyHost
        {
            get => _shellyConfig.Host;
            set
            {
                string host = value ?? string.Empty;
                if (_shellyConfig.Host == host) return;
                _shellyConfig.Host = host;
                OnPropertyChanged();
            }
        }

        public string ShellyStatus
        {
            get => _shellyStatus;
            set { _shellyStatus = value; OnPropertyChanged(); }
        }

        public ObservableCollection<LibreSensorReading> AvailableSensors
        {
            get => _availableSensors;
            set { _availableSensors = value; OnPropertyChanged(); ApplyFilter(); }
        }

        public ObservableCollection<SelectedSensorModel> SelectedSensors
        {
            get => _selectedSensors;
            set { _selectedSensors = value; OnPropertyChanged(); }
        }

        public ObservableCollection<LibreSensorReading> FilteredSensors
        {
            get => _filteredSensors;
            set { _filteredSensors = value; OnPropertyChanged(); }
        }

        public LibreSensorReading? SelectedAvailableSensor
        {
            get => _selectedAvailableSensor;
            set
            {
                _selectedAvailableSensor = value;
                OnPropertyChanged();
                if (value != null)
                    AliasInput = value.LabelOrig;
                ((RelayCommand)AddMappingCommand).RaiseCanExecuteChanged();
            }
        }

        public SelectedSensorModel? SelectedMapping
        {
            get => _selectedMapping;
            set
            {
                _selectedMapping = value;
                OnPropertyChanged();
                ((RelayCommand)RemoveMappingCommand).RaiseCanExecuteChanged();
            }
        }

        public string AliasInput
        {
            get => _aliasInput;
            set
            {
                _aliasInput = value;
                OnPropertyChanged();
                ((RelayCommand)AddMappingCommand).RaiseCanExecuteChanged();
            }
        }

        public string SearchText
        {
            get => _searchText;
            set
            {
                _searchText = value;
                OnPropertyChanged();
                ApplyFilter();
            }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        public bool IsAvailable
        {
            get => _isAvailable;
            set { _isAvailable = value; OnPropertyChanged(); }
        }

        public ICommand RefreshCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand AddMappingCommand { get; }
        public ICommand RemoveMappingCommand { get; }

        private void StartAutoRefresh()
        {
            _refreshTimer = new System.Timers.Timer(2000);
            _refreshTimer.Elapsed += (s, e) => RefreshAvailableSensors();
            _refreshTimer.AutoReset = true;
            _refreshTimer.Start();
        }

        private void LoadConfig()
        {
            try
            {
                string path = SensorMappingConfig.DefaultConfigPath;
                var loaded = SensorMappingConfig.Load(path);
                SelectedSensors = loaded;
                StatusMessage = $"{loaded.Count} mapping(s) loaded";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error loading config: {ex.Message}";
            }
        }

        private async void Refresh()
        {
            ShellyConfig shellySnapshot = _shellyConfig.Clone();
            await System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    FullRefreshAvailableSensors(shellySnapshot);
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Error: {ex.Message}";
                }
            });
        }

        private System.Collections.Generic.List<LibreSensorReading> ReadAllSensorsCombined(
            ShellyConfig shellyConfig, out bool lhmAvailable, out string shellyStatus)
        {
            var sensors = new System.Collections.Generic.List<LibreSensorReading>();
            lhmAvailable = _reader.IsAvailable();
            if (lhmAvailable)
                sensors.AddRange(_reader.ReadAllSensors());

            shellyStatus = "Disabled";
            if (shellyConfig.Enabled && !string.IsNullOrWhiteSpace(shellyConfig.Host))
            {
                var shellySensors = _shellyProvider.ReadSensors(shellyConfig);
                if (shellySensors.Count > 0)
                {
                    sensors.AddRange(shellySensors);
                    var power = shellySensors[0];
                    shellyStatus = $"{power.Value.ToString("F1", CultureInfo.InvariantCulture)} {power.Unit} ({ShellyProvider.DeviceName})";
                }
                else
                {
                    shellyStatus = string.IsNullOrWhiteSpace(_shellyProvider.LastError)
                        ? "No reading"
                        : "Error: " + _shellyProvider.LastError;
                }
            }
            else if (shellyConfig.Enabled)
            {
                shellyStatus = "Host / IP required";
            }

            return sensors;
        }

        private void FullRefreshAvailableSensors(ShellyConfig shellyConfig)
        {
            try
            {
                var sensors = ReadAllSensorsCombined(shellyConfig, out bool lhmAvailable, out string shellyStatus);
                IsAvailable = lhmAvailable;
                App.Current?.Dispatcher.Invoke(() =>
                {
                    AvailableSensors = new ObservableCollection<LibreSensorReading>(sensors);
                    ShellyStatus = shellyStatus;
                    if (lhmAvailable)
                        StatusMessage = $"{sensors.Count} sensor(s) found";
                    else if (sensors.Count > 0)
                        StatusMessage = $"{sensors.Count} Shelly sensor(s) found (LibreHardwareMonitor unavailable)";
                    else
                        StatusMessage = "LibreHardwareMonitor not available (run as Admin?)";
                    UpdateSelectedSensorLiveValues(sensors);
                });
            }
            catch
            {
            }
        }

        private void RefreshAvailableSensors()
        {
            try
            {
                ShellyConfig shellySnapshot = _shellyConfig.Clone();
                var sensors = ReadAllSensorsCombined(shellySnapshot, out bool lhmAvailable, out string shellyStatus);
                IsAvailable = lhmAvailable;
                App.Current?.Dispatcher.Invoke(() =>
                {
                    ShellyStatus = shellyStatus;
                    if (lhmAvailable)
                        StatusMessage = $"{sensors.Count} sensor(s) found";
                    else if (sensors.Count > 0)
                        StatusMessage = $"{sensors.Count} Shelly sensor(s) found (LibreHardwareMonitor unavailable)";
                    UpdateSelectedSensorLiveValues(sensors);
                });
            }
            catch
            {
            }
        }

        private void UpdateSelectedSensorLiveValues(System.Collections.Generic.List<LibreSensorReading> allSensors)
        {
            foreach (var sel in SelectedSensors)
            {
                var match = allSensors.FirstOrDefault(s =>
                    s.LabelOrig == sel.LabelOrig &&
                    s.DeviceName == sel.DeviceName &&
                    (string.IsNullOrEmpty(sel.ReadingType) || s.ReadingType == sel.ReadingType));

                if (match != null)
                {
                    sel.CurrentValue = match.Value;
                    sel.Unit = match.Unit;
                }
            }
        }

        private void ApplyFilter()
        {
            if (string.IsNullOrWhiteSpace(SearchText))
            {
                FilteredSensors = new ObservableCollection<LibreSensorReading>(AvailableSensors);
                return;
            }

            var filtered = AvailableSensors
                .Where(s =>
                    s.DeviceName.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.LabelOrig.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    s.LabelUser.IndexOf(SearchText, StringComparison.OrdinalIgnoreCase) >= 0)
                .ToList();

            FilteredSensors = new ObservableCollection<LibreSensorReading>(filtered);
        }

        private void AddMapping()
        {
            if (SelectedAvailableSensor == null || string.IsNullOrWhiteSpace(AliasInput))
                return;

            string alias = AliasInput.Trim();

            if (SelectedSensors.Any(s => s.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase)))
            {
                StatusMessage = $"Alias '{alias}' already exists";
                return;
            }

            var model = new SelectedSensorModel
            {
                Alias = alias,
                LabelOrig = SelectedAvailableSensor.LabelOrig,
                DeviceName = SelectedAvailableSensor.DeviceName,
                ReadingType = SelectedAvailableSensor.ReadingType,
                CurrentValue = SelectedAvailableSensor.Value,
                Unit = SelectedAvailableSensor.Unit,
            };

            if (SelectedAvailableSensor.DeviceName == ShellyProvider.DeviceName &&
                SelectedAvailableSensor.LabelOrig == ShellyProvider.WallPowerLabel)
            {
                model.Min = 0;
                model.Max = 500;
                model.Decimals = 1;
            }

            SelectedSensors.Add(model);
            AliasInput = string.Empty;
            StatusMessage = $"Added '{alias}'";
            ((RelayCommand)SaveCommand).RaiseCanExecuteChanged();
        }

        private void RemoveMapping()
        {
            if (SelectedMapping == null)
                return;

            string alias = SelectedMapping.Alias;
            SelectedSensors.Remove(SelectedMapping);
            SelectedMapping = null;
            StatusMessage = $"Removed '{alias}'";
            ((RelayCommand)SaveCommand).RaiseCanExecuteChanged();
        }

        private void LoadLocalization()
        {
            _localization = LocalizationSettings.Load(LocalizationSettings.DefaultConfigPath);
            OnPropertyChanged(nameof(LocalizationEnabled));
            OnPropertyChanged(nameof(LocalizationCulture));
            OnPropertyChanged(nameof(LocalizationTimeFormat));
            OnPropertyChanged(nameof(LocalizationDayFormat));
            OnPropertyChanged(nameof(LocalizationDateFormat));
            UpdateLocalizationPreview();
        }

        private void LoadShelly()
        {
            _shellyConfig = ShellyConfig.Load(ShellyConfig.DefaultConfigPath);
            OnPropertyChanged(nameof(ShellyEnabled));
            OnPropertyChanged(nameof(ShellyHost));
        }

        private void UpdateLocalizationPreview()
        {
            LocalizationPreview = _localization.GetPreview();
        }

        private void Save()
        {
            try
            {
                // Enabling the Shelly provider is enough to use Wall Power.
                // Make the mapping visible in the editor as well unless the
                // user already configured a Shelly wall power mapping.
                bool hasShellyMapping = SelectedSensors.Any(s =>
                    s.DeviceName == ShellyProvider.DeviceName &&
                    s.LabelOrig == ShellyProvider.WallPowerLabel &&
                    (string.IsNullOrEmpty(s.ReadingType) || s.ReadingType == ShellyProvider.WallPowerReadingType));
                if (_shellyConfig.Enabled &&
                    !string.IsNullOrWhiteSpace(_shellyConfig.Host) &&
                    !hasShellyMapping)
                {
                    SelectedSensors.Add(new SelectedSensorModel
                    {
                        Alias = ShellyProvider.WallPowerLabel,
                        LabelOrig = ShellyProvider.WallPowerLabel,
                        DeviceName = ShellyProvider.DeviceName,
                        ReadingType = ShellyProvider.WallPowerReadingType,
                        Unit = "W",
                        Min = 0,
                        Max = 500,
                        Decimals = 1
                    });
                }

                string path = SensorMappingConfig.DefaultConfigPath;
                SensorMappingConfig.Save(SelectedSensors, path);
                string locPath = LocalizationSettings.DefaultConfigPath;
                _localization.Save(locPath);
                string shellyPath = ShellyConfig.DefaultConfigPath;
                _shellyConfig.Save(shellyPath);
                StatusMessage = $"Saved {SelectedSensors.Count} mapping(s) to {path}, localization and Shelly config";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error saving: {ex.Message}";
            }
        }

        public void Stop()
        {
            _refreshTimer?.Stop();
            _refreshTimer?.Dispose();
            _shellyProvider.Dispose();
            _reader.Dispose();
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected virtual void OnPropertyChanged(string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    public class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool>? _canExecute;

        public RelayCommand(Action execute, Func<bool>? canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler? CanExecuteChanged
        {
            add { CommandManager.RequerySuggested += value; }
            remove { CommandManager.RequerySuggested -= value; }
        }

        public bool CanExecute(object? parameter)
        {
            return _canExecute?.Invoke() ?? true;
        }

        public void Execute(object? parameter)
        {
            _execute();
        }

        public void RaiseCanExecuteChanged()
        {
            CommandManager.InvalidateRequerySuggested();
        }
    }
}

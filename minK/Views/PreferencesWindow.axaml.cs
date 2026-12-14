using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using mink.Models;
using mink.Services;
using System;
using System.Globalization;
using System.Threading.Tasks;

namespace mink.Views
{
    public partial class PreferencesWindow : Window
    {
        private readonly AppSettings _current;
        private readonly UpdateService _updateService;
        private readonly ThermalMonitorService _thermalProbe = new();
        private readonly bool _hasUnsavedTabs;
        private readonly Action? _onInstallerLaunchedShutdown;
        private DateTimeOffset? _manualCheckRecordedUtc;
        private bool _startupConfigured;
        private string _startupMode;
        private string _startupBlankTypeKey;
        private string _startupCustomPath;

        public AppSettings? ResultSettings { get; private set; }

        public PreferencesWindow() : this(new AppSettings(), new UpdateService(), false, null)
        {
        }

        public PreferencesWindow(
            AppSettings current,
            UpdateService? updateService = null,
            bool hasUnsavedTabs = false,
            Action? onInstallerLaunchedShutdown = null)
        {
            InitializeComponent();
            _current = current;
            _updateService = updateService ?? new UpdateService();
            _hasUnsavedTabs = hasUnsavedTabs;
            _onInstallerLaunchedShutdown = onInstallerLaunchedShutdown;
            Closed += (_, _) => _thermalProbe.Dispose();

            FontSizeBox.Text = current.FontSize.ToString(CultureInfo.InvariantCulture);
            TabSizeCombo.SelectedIndex = current.TabSize == 4 ? 1 : 0;
            WordWrapCheck.IsChecked = current.WordWrap;
            ShowMinimapCheck.IsChecked = current.ShowMinimap;
            AutoCloseCheck.IsChecked = current.AutoCloseTagsAndBrackets;

            DefaultPreviewModeCombo.SelectedIndex = current.DefaultLivePreview ? 0 : 1;
            ShowPreviewStartupCheck.IsChecked = current.ShowPreviewOnStartup;
            ShowAgentStartupCheck.IsChecked = current.ShowAgentOnStartup;

            _startupConfigured = current.HasConfiguredStartupDocument;
            _startupMode = current.StartupDocumentMode ?? "demo";
            _startupBlankTypeKey = current.StartupBlankTypeKey ?? "markdown";
            _startupCustomPath = current.StartupCustomFilePath ?? "";
            UpdateStartupSummaryLabel();

            PipelineModeCombo.SelectedIndex = (current.AgentPipelineMode ?? "auto").ToLowerInvariant() switch
            {
                "team" => 1,
                "single" => 2,
                _ => 0
            };
            ThermalGuardCheck.IsChecked = current.ThermalGuardEnabled;
            ThermalPauseBox.Text = current.ThermalPauseCelsius.ToString(CultureInfo.InvariantCulture);
            ThermalResumeBox.Text = current.ThermalResumeCelsius.ToString(CultureInfo.InvariantCulture);
            TurnCooldownBox.Text = current.InterTurnCooldownSeconds.ToString(CultureInfo.InvariantCulture);
            BatteryBreatherCheck.IsChecked = current.PauseBetweenTurnsOnBattery;

            RefreshThermalProbeDisplay();

            InstalledVersionText.Text = $"Installed: minK v{UpdateService.CurrentVersion}";
            CheckOnLaunchBox.IsChecked = current.CheckForUpdatesOnLaunch;
            PeriodicUpdateCheckBox.IsChecked = current.PeriodicUpdateCheckEnabled;
            PeriodicIntervalCombo.SelectedIndex = UpdateService.NormalizeIntervalDays(current.PeriodicUpdateIntervalDays) switch
            {
                60 => 1,
                120 => 2,
                _ => 0
            };
            SyncPeriodicControlsState();

            ConfirmClearChatCheck.IsChecked = current.ConfirmClearChat;
        }

        private async void OnConfigureStartupDocClick(object? sender, RoutedEventArgs e)
        {
            var draft = _current.Clone();
            draft.StartupDocumentMode = _startupMode;
            draft.StartupBlankTypeKey = _startupBlankTypeKey;
            draft.StartupCustomFilePath = _startupCustomPath;

            var dlg = new StartupChoiceWindow(draft, openedFromPreferences: true);
            await dlg.ShowDialog<bool>(this);
            if (dlg.Result != null)
            {
                _startupConfigured = true;
                _startupMode = dlg.Result.Mode;
                _startupBlankTypeKey = dlg.Result.BlankTypeKey;
                _startupCustomPath = dlg.Result.CustomFilePath;
                UpdateStartupSummaryLabel();
            }
        }

        private void UpdateStartupSummaryLabel()
        {
            string label = (_startupMode ?? "demo").ToLowerInvariant() switch
            {
                "blank_html" => "Blank HTML Document (untitled-1.html)",
                "blank_type" => $"Blank {NewFileTypeCatalog.ResolveByKeyOrDefault(_startupBlankTypeKey).DisplayName} ({NewFileTypeCatalog.ResolveByKeyOrDefault(_startupBlankTypeKey).DefaultExtension})",
                "custom_file" when !string.IsNullOrWhiteSpace(_startupCustomPath) => $"Custom File: {System.IO.Path.GetFileName(_startupCustomPath)}",
                _ => "Rainbow Splatter Demo (index.html + style.css + script.js)"
            };
            StartupDocSummaryText.Text = label;
        }

        private void OnProbeSensorsClick(object? sender, RoutedEventArgs e)
        {
            RefreshThermalProbeDisplay();
        }

        private void RefreshThermalProbeDisplay()
        {
            var snap = _thermalProbe.ReadCurrentSnapshot();
            ThermalSensorStatusText.Text = $"Detected: {snap.FormatSummary()}";
            ThermalSensorStatusText.Foreground = snap.HasTemperatureSensor
                ? SolidColorBrush.Parse("#3FB950")
                : SolidColorBrush.Parse("#9A9A9A");
        }

        private void OnPeriodicModeChanged(object? sender, RoutedEventArgs e)
        {
            SyncPeriodicControlsState();
        }

        private void SyncPeriodicControlsState()
        {
            bool periodicEnabled = PeriodicUpdateCheckBox.IsChecked == true;
            PeriodicIntervalCombo.IsEnabled = periodicEnabled;

            if (periodicEnabled && _current.NextScheduledUpdateCheckUtc.HasValue)
            {
                var localNext = _current.NextScheduledUpdateCheckUtc.Value.ToLocalTime();
                PeriodicTimerHintText.Text = localNext > DateTimeOffset.Now
                    ? $"Next automatic check scheduled after {localNext:MMM d, yyyy}."
                    : "Periodic check is due and will run on next launch.";
                PeriodicTimerHintText.IsVisible = true;
            }
            else if (periodicEnabled)
            {
                PeriodicTimerHintText.Text = "Will check on next launch and start the selected cooldown timer.";
                PeriodicTimerHintText.IsVisible = true;
            }
            else
            {
                PeriodicTimerHintText.IsVisible = false;
            }
        }

        private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
        {
            CheckUpdatesBtn.IsEnabled = false;
            UpdateStatusText.IsVisible = true;
            UpdateStatusText.Foreground = SolidColorBrush.Parse("#CCCCCC");
            UpdateStatusText.Text = "Checking GitHub Releases for updates...";

            var result = await Task.Run(() => _updateService.CheckForUpdatesAsync());
            CheckUpdatesBtn.IsEnabled = true;

            if (!result.ReachedServer)
            {
                UpdateStatusText.Foreground = SolidColorBrush.Parse("#F85149");
                UpdateStatusText.Text = $"● Could not reach GitHub Releases ({result.ErrorMessage ?? "Check internet connection"}).";
                return;
            }

            _manualCheckRecordedUtc = DateTimeOffset.UtcNow;

            if (!result.IsUpdateAvailable || result.Release == null)
            {
                UpdateStatusText.Foreground = SolidColorBrush.Parse("#3FB950");
                UpdateStatusText.Text = $"● You're up to date — minK v{UpdateService.CurrentVersion} is the latest release.";
                return;
            }

            UpdateStatusText.Foreground = SolidColorBrush.Parse("#56D4FF");
            UpdateStatusText.Text = $"✦ New release found: minK v{result.Release.Version}!";

            var updateDlg = new UpdateWindow(result.Release, _updateService, _hasUnsavedTabs);
            await updateDlg.ShowDialog<bool>(this);

            if (updateDlg.InstallerLaunched)
            {
                ResultSettings = BuildUpdatedSettings();
                Close(true);
                _onInstallerLaunchedShutdown?.Invoke();
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            ResultSettings = null;
            Close(false);
        }

        private void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            ResultSettings = BuildUpdatedSettings();
            Close(true);
        }

        private AppSettings BuildUpdatedSettings()
        {
            if (!int.TryParse(FontSizeBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fontSize))
            {
                fontSize = 14;
            }
            fontSize = Math.Clamp(fontSize, 9, 36);

            int tabSize = TabSizeCombo.SelectedIndex == 1 ? 4 : 2;
            bool defaultLive = DefaultPreviewModeCombo.SelectedIndex != 1;

            string pipelineMode = PipelineModeCombo.SelectedIndex switch
            {
                1 => "team",
                2 => "single",
                _ => "auto"
            };

            if (!int.TryParse(ThermalPauseBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pauseC))
            {
                pauseC = 83;
            }
            pauseC = Math.Clamp(pauseC, 55, 105);

            if (!int.TryParse(ThermalResumeBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int resumeC))
            {
                resumeC = 72;
            }
            resumeC = Math.Clamp(resumeC, 40, pauseC - 3);

            if (!int.TryParse(TurnCooldownBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int breatherSec))
            {
                breatherSec = 0;
            }
            breatherSec = Math.Clamp(breatherSec, 0, 30);

            bool checkOnLaunch = CheckOnLaunchBox.IsChecked ?? false;
            bool periodicEnabled = PeriodicUpdateCheckBox.IsChecked ?? false;
            int intervalDays = PeriodicIntervalCombo.SelectedIndex switch
            {
                1 => 60,
                2 => 120,
                _ => 30
            };

            var updated = _current.Clone();
            updated.FontSize = fontSize;
            updated.TabSize = tabSize;
            updated.WordWrap = WordWrapCheck.IsChecked ?? true;
            updated.ShowMinimap = ShowMinimapCheck.IsChecked ?? true;
            updated.AutoCloseTagsAndBrackets = AutoCloseCheck.IsChecked ?? true;
            updated.DefaultLivePreview = defaultLive;
            updated.ShowPreviewOnStartup = ShowPreviewStartupCheck.IsChecked ?? true;
            updated.ShowAgentOnStartup = ShowAgentStartupCheck.IsChecked ?? true;
            updated.HasConfiguredStartupDocument = _startupConfigured;
            updated.StartupDocumentMode = _startupMode;
            updated.StartupBlankTypeKey = _startupBlankTypeKey;
            updated.StartupCustomFilePath = _startupCustomPath;

            updated.AgentPipelineMode = pipelineMode;
            updated.ThermalGuardEnabled = ThermalGuardCheck.IsChecked ?? false;
            updated.ThermalPauseCelsius = pauseC;
            updated.ThermalResumeCelsius = resumeC;
            updated.InterTurnCooldownSeconds = breatherSec;
            updated.PauseBetweenTurnsOnBattery = BatteryBreatherCheck.IsChecked ?? true;

            updated.ConfirmClearChat = ConfirmClearChatCheck.IsChecked ?? true;

            updated.CheckForUpdatesOnLaunch = checkOnLaunch;
            updated.PeriodicUpdateCheckEnabled = periodicEnabled;
            updated.PeriodicUpdateIntervalDays = intervalDays;

            if (_manualCheckRecordedUtc.HasValue)
            {
                updated.LastUpdateCheckUtc = _manualCheckRecordedUtc.Value;
                if (periodicEnabled)
                {
                    updated.NextScheduledUpdateCheckUtc = _manualCheckRecordedUtc.Value.AddDays(intervalDays);
                }
            }
            else if (!periodicEnabled)
            {
                updated.NextScheduledUpdateCheckUtc = null;
            }
            else if (!_current.PeriodicUpdateCheckEnabled)
            {
                updated.NextScheduledUpdateCheckUtc = null;
            }
            else if (updated.LastUpdateCheckUtc.HasValue && _current.PeriodicUpdateIntervalDays != intervalDays)
            {
                updated.NextScheduledUpdateCheckUtc = updated.LastUpdateCheckUtc.Value.AddDays(intervalDays);
            }

            return updated;
        }
    }
}

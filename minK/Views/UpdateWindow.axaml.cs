using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using mink.Services;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Views
{
    public partial class UpdateWindow : Window
    {
        private readonly UpdateReleaseInfo _release;
        private readonly UpdateService _updateService;
        private CancellationTokenSource? _downloadCts;
        private bool _isDownloading;

        public bool InstallerLaunched { get; private set; }

        public UpdateWindow() : this(new UpdateReleaseInfo { TagName = "v1.1.1", Version = "1.1.1" }, new UpdateService(), false)
        {
        }

        public UpdateWindow(UpdateReleaseInfo release, UpdateService updateService, bool hasUnsavedTabs)
        {
            InitializeComponent();
            _release = release;
            _updateService = updateService;

            TitleText.Text = string.IsNullOrWhiteSpace(release.ReleaseTitle)
                ? $"minK v{release.Version} Available"
                : release.ReleaseTitle;

            VersionSubtitleText.Text = $"Installed: v{UpdateService.CurrentVersion}  →  Latest: v{release.Version}";
            UnsavedWarningBanner.IsVisible = hasUnsavedTabs;

            ReleaseNotesText.Text = string.IsNullOrWhiteSpace(release.ReleaseNotes)
                ? $"A newer release of minK (v{release.Version}) is available on GitHub Releases."
                : release.ReleaseNotes.Trim();

            Closed += (_, _) =>
            {
                _downloadCts?.Cancel();
                _downloadCts?.Dispose();
                _downloadCts = null;
            };
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            if (_isDownloading)
            {
                _downloadCts?.Cancel();
                return;
            }

            InstallerLaunched = false;
            Close(false);
        }

        private async void OnInstallClick(object? sender, RoutedEventArgs e)
        {
            if (_isDownloading) return;

            _isDownloading = true;
            InstallBtn.IsEnabled = false;
            CancelBtn.Content = "Cancel Download";
            ProgressPanel.IsVisible = true;
            DownloadProgressBar.IsIndeterminate = true;
            DownloadProgressBar.Value = 0;
            ProgressStatusText.Foreground = SolidColorBrush.Parse("#CCCCCC");
            ProgressStatusText.Text = $"Connecting to GitHub Releases ({_release.InstallerFileName})...";

            var cts = new CancellationTokenSource();
            _downloadCts = cts;

            var progressReporter = new Progress<UpdateDownloadProgress>(p =>
            {
                if (p.TotalBytes is > 0)
                {
                    DownloadProgressBar.IsIndeterminate = false;
                    DownloadProgressBar.Value = p.Percentage;
                    double recvMb = p.BytesReceived / (1024.0 * 1024.0);
                    double totalMb = p.TotalBytes.Value / (1024.0 * 1024.0);
                    ProgressStatusText.Text = $"Downloading {_release.InstallerFileName} — {recvMb:0.0} / {totalMb:0.0} MB ({p.Percentage:0}%)";
                }
                else
                {
                    DownloadProgressBar.IsIndeterminate = true;
                    double recvMb = p.BytesReceived / (1024.0 * 1024.0);
                    ProgressStatusText.Text = $"Downloading {_release.InstallerFileName} — {recvMb:0.0} MB received...";
                }
            });

            try
            {
                string installerPath = await Task.Run(
                    () => _updateService.DownloadInstallerAsync(_release, progressReporter, cts.Token),
                    cts.Token);

                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 100;
                ProgressStatusText.Foreground = SolidColorBrush.Parse("#3FB950");
                ProgressStatusText.Text = "✓ Download verified. Launching installer and closing minK...";

                await Task.Delay(250, cts.Token);

                UpdateService.LaunchInstallerProcess(installerPath);
                InstallerLaunched = true;
                _isDownloading = false;
                Close(true);
            }
            catch (OperationCanceledException)
            {
                _isDownloading = false;
                InstallBtn.IsEnabled = true;
                CancelBtn.Content = "Later";
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Value = 0;
                ProgressStatusText.Foreground = SolidColorBrush.Parse("#D29922");
                ProgressStatusText.Text = "Download canceled.";
            }
            catch (Exception ex)
            {
                _isDownloading = false;
                InstallBtn.IsEnabled = true;
                InstallBtn.Content = "↻ Retry Download";
                CancelBtn.Content = "Close";
                DownloadProgressBar.IsIndeterminate = false;
                ProgressStatusText.Foreground = SolidColorBrush.Parse("#F85149");
                ProgressStatusText.Text = $"Update failed: {ex.Message}";
            }
            finally
            {
                if (_downloadCts == cts)
                {
                    _downloadCts = null;
                }
                cts.Dispose();
            }
        }
    }
}

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using mink.Coat.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace mink.Coat
{
    public partial class CoatWindow : Window
    {
        private readonly CoatProvisioningService _provisioner = new();
        private HardwareProfile _hardware = new();
        private List<EvaluatedModelOption> _catalog = new();
        private CancellationTokenSource? _provisionCts;

        public CoatWindow()
        {
            InitializeComponent();

            string? existingModelsEnv = Environment.GetEnvironmentVariable("OLLAMA_MODELS");
            if (!string.IsNullOrWhiteSpace(existingModelsEnv))
            {
                ModelsFolderBox.Text = existingModelsEnv;
            }

            var (hasStartMenu, hasDesktop) = ShortcutInstallerService.CheckExistingShortcuts();
            if (hasStartMenu || hasDesktop)
            {
                StartMenuShortcutCheck.IsChecked = hasStartMenu;
                DesktopShortcutCheck.IsChecked = hasDesktop;
            }
            RemoveShortcutsBtn.IsVisible = hasStartMenu || hasDesktop;

            Opened += async (_, _) => await RefreshHardwareAndCatalogAsync();
        }

        private async void OnRescanClick(object? sender, RoutedEventArgs e)
        {
            await RefreshHardwareAndCatalogAsync();
        }

        private async Task RefreshHardwareAndCatalogAsync()
        {
            RescanBtn.IsEnabled = false;
            string? customDir = string.IsNullOrWhiteSpace(ModelsFolderBox.Text) ? null : ModelsFolderBox.Text.Trim();
            string baseUrl = CoatProvisioningService.NormalizeBaseUrl(EndpointBox.Text);

            var (hw, runtime) = await Task.Run(async () =>
            {
                var scanned = HardwareProfilerService.ScanDevice(customDir);
                var rt = await _provisioner.ProbeRuntimeAsync(baseUrl).ConfigureAwait(false);
                return (scanned, rt);
            });

            _hardware = hw;
            HardwareHeadlineText.Text = $"{hw.ComputeHeadline}  •  {hw.CpuName} ({hw.LogicalCores} threads{(hw.HasAvx2 ? ", AVX2" : "")})";
            HardwareSublineText.Text = hw.MemoryAndStorageSummary;

            if (runtime.IsServerRunning)
            {
                RuntimeStatusBadge.Foreground = SolidColorBrush.Parse("#4ADE80");
                RuntimeStatusBadge.Text = $"● Ollama Online ({runtime.InstalledModels.Count} local model(s))";
            }
            else if (runtime.IsBinaryInstalled)
            {
                RuntimeStatusBadge.Foreground = SolidColorBrush.Parse("#FBBF24");
                RuntimeStatusBadge.Text = "● Ollama Installed (Server dormant — minK COAT will start it automatically)";
            }
            else
            {
                RuntimeStatusBadge.Foreground = SolidColorBrush.Parse("#94A3B8");
                RuntimeStatusBadge.Text = "○ Ollama Not Installed Yet — minK COAT will download & set it up automatically";
            }

            _catalog = ModelCatalogService.EvaluateForHardware(hw, runtime.InstalledModels);
            ModelCatalogList.ItemsSource = _catalog;

            var top = _catalog.FirstOrDefault(m => m.IsTopRecommendation) ?? _catalog.FirstOrDefault();
            if (top != null)
            {
                ModelCatalogList.SelectedItem = top;
            }

            RescanBtn.IsEnabled = true;
        }

        private void OnModelSelectionChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (ModelCatalogList.SelectedItem is not EvaluatedModelOption opt) return;

            DetailModelTitle.Text = opt.Spec.DisplayName;
            DetailPublisherText.Text = opt.Spec.PublisherAndLicense;
            DetailTagCode.Text = opt.Spec.Tag;
            DetailFitNote.Text = opt.DeviceFitExplanation;
            DetailSpeedNote.Text = opt.EstimatedSpeedNote;
            DetailPowerNote.Text = opt.Spec.PowerProfileNote;
            DetailAbilityNote.Text = opt.Spec.QualitativeAbilityNote;

            ContextCombo.SelectedIndex = opt.RecommendedContextWindow switch
            {
                4096 => 0,
                16384 => 2,
                32768 => 3,
                _ => 1
            };

            ProvisionBtn.Content = opt.IsInstalledLocally
                ? $"✓ Set {opt.Spec.Tag} & Configure minK"
                : $"⚡ Pull {opt.Spec.Tag} ({opt.Spec.DownloadSizeGb:F1} GB) & Configure minK";
        }

        private async void OnBrowseModelsFolderClick(object? sender, RoutedEventArgs e)
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Select Model Weights Storage Folder — minK COAT",
                AllowMultiple = false
            });
            string? chosen = folders?.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(chosen))
            {
                ModelsFolderBox.Text = chosen;
                await RefreshHardwareAndCatalogAsync();
            }
        }

        private void OnRemoveShortcutsClick(object? sender, RoutedEventArgs e)
        {
            ShortcutInstallerService.RemoveChatAppShortcutsAndRegistration();
            StartMenuShortcutCheck.IsChecked = false;
            DesktopShortcutCheck.IsChecked = false;
            RemoveShortcutsBtn.IsVisible = false;
            ProgressStageText.Text = "Removed minK Chat shortcuts and Windows app listing.";
        }

        private void OnCancelProvisionClick(object? sender, RoutedEventArgs e)
        {
            _provisionCts?.Cancel();
        }

        private async void OnProvisionClick(object? sender, RoutedEventArgs e)
        {
            if (ModelCatalogList.SelectedItem is not EvaluatedModelOption selected) return;

            string baseUrl = CoatProvisioningService.NormalizeBaseUrl(EndpointBox.Text);
            EndpointBox.Text = baseUrl;
            string? customDir = string.IsNullOrWhiteSpace(ModelsFolderBox.Text) ? null : ModelsFolderBox.Text.Trim();

            int contextWin = 8192;
            if (ContextCombo.SelectedItem is ComboBoxItem cItem &&
                int.TryParse(cItem.Content?.ToString(), out int parsedCtx))
            {
                contextWin = parsedCtx;
            }

            string keepAlive = "5m";
            if (KeepAliveCombo.SelectedItem is ComboBoxItem kItem &&
                !string.IsNullOrWhiteSpace(kItem.Content?.ToString()))
            {
                keepAlive = kItem.Content!.ToString()!.Trim();
            }

            bool wantStartMenu = StartMenuShortcutCheck.IsChecked == true;
            bool wantDesktop = DesktopShortcutCheck.IsChecked == true;

            if (!selected.IsInstalledLocally && _hardware.FreeDiskGb < selected.Spec.DownloadSizeGb + 0.8)
            {
                ProgressStageText.Foreground = SolidColorBrush.Parse("#F87171");
                ProgressStageText.Text = $"Not enough free space on {_hardware.TargetDriveRoot} ({_hardware.FreeDiskGb:F1} GB free, need ~{selected.Spec.DownloadSizeGb + 0.8:F1} GB).";
                ProgressDetailText.Text = "Choose another drive using 'Model Weights Directory → Browse...' above.";
                return;
            }

            _provisionCts?.Cancel();
            var cts = new CancellationTokenSource();
            _provisionCts = cts;

            SetProvisionBusyState(true);
            ProgressStageText.Foreground = SolidColorBrush.Parse("#E2E8F0");

            var progress = new Progress<ProvisionProgressUpdate>(upd =>
            {
                ProgressStageText.Text = upd.StageLabel;
                ProgressDetailText.Text = upd.DetailText;
                if (upd.Percentage.HasValue)
                {
                    ProvisionProgressBar.IsIndeterminate = false;
                    ProvisionProgressBar.Value = upd.Percentage.Value;
                }
                else
                {
                    ProvisionProgressBar.IsIndeterminate = true;
                }
            });

            try
            {
                bool serverReady = await Task.Run(() =>
                    _provisioner.EnsureOllamaRunningOrInstallAsync(baseUrl, customDir, progress, cts.Token));

                if (!serverReady)
                {
                    throw new InvalidOperationException("Ollama service did not respond on port 11434 after startup.");
                }

                // Stamp commissioning start so minK Chat / minK queue prompts gracefully even if opened during final warm-up
                CoatProvisioningService.RecordModelCommissioned(selected.Spec.Tag);

                await Task.Run(() =>
                    _provisioner.PullModelWithProgressAsync(baseUrl, selected.Spec.Tag, progress, cts.Token));

                selected.IsInstalledLocally = true;

                CoatProvisioningService.WriteConfigurationToMinkSettings(
                    baseUrl,
                    selected.Spec.Tag,
                    contextWin,
                    keepAlive,
                    selected.RecommendedMinkMode);

                string? chatExe = ShortcutInstallerService.LocateChatExecutable();
                if (!string.IsNullOrEmpty(chatExe))
                {
                    ShortcutInstallerService.ApplyShortcutPreferences(
                        chatExe,
                        selected.Spec.Tag,
                        wantStartMenu,
                        wantDesktop);
                }

                var (hasSm, hasDesk) = ShortcutInstallerService.CheckExistingShortcuts();
                RemoveShortcutsBtn.IsVisible = hasSm || hasDesk;

                ProvisionProgressBar.IsIndeterminate = false;
                ProvisionProgressBar.Value = 100;
                ProgressStageText.Foreground = SolidColorBrush.Parse("#4ADE80");
                ProgressStageText.Text = $"✓ Ready! Configured minK & minK Chat with {selected.Spec.Tag} ({contextWin:N0} ctx).";
                ProgressDetailText.Text = (wantStartMenu || wantDesktop)
                    ? "Saved settings.json and installed requested minK Chat app shortcuts."
                    : "Saved settings.json (shortcuts skipped as requested). Open minK or minK Chat anytime!";

                await RefreshHardwareAndCatalogAsync();
            }
            catch (OperationCanceledException)
            {
                ProgressStageText.Foreground = SolidColorBrush.Parse("#FBBF24");
                ProgressStageText.Text = "Provisioning canceled.";
                ProgressDetailText.Text = "Partial model layers remain cached and can be resumed anytime.";
            }
            catch (Exception ex)
            {
                ProgressStageText.Foreground = SolidColorBrush.Parse("#F87171");
                ProgressStageText.Text = "Provisioning encountered an error.";
                ProgressDetailText.Text = ex.Message;
            }
            finally
            {
                SetProvisionBusyState(false);
            }
        }

        private void SetProvisionBusyState(bool busy)
        {
            ProvisionBtn.IsVisible = !busy;
            CancelProvisionBtn.IsVisible = busy;
            ProvisionProgressBar.IsVisible = busy;
            ModelCatalogList.IsEnabled = !busy;
            RescanBtn.IsEnabled = !busy;
        }

        private void OnLaunchChatClick(object? sender, RoutedEventArgs e)
        {
            string? chatExe = ShortcutInstallerService.LocateChatExecutable();
            if (!string.IsNullOrEmpty(chatExe))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = chatExe, UseShellExecute = true });
                }
                catch { }
            }
            else
            {
                ProgressDetailText.Text = "minKChat.exe was not found in the current installation folder.";
            }
        }

        private void OnLaunchMinkClick(object? sender, RoutedEventArgs e)
        {
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "minK.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "minK", "minK.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "minK", "minK.exe"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "minK", "minK.exe"))
            };

            string? minkExe = candidates.FirstOrDefault(File.Exists);
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = minkExe ?? "mink",
                    UseShellExecute = true
                });
            }
            catch
            {
                ProgressDetailText.Text = "minK is not installed yet — install the minK Windows Setup package.";
            }
        }
    }
}

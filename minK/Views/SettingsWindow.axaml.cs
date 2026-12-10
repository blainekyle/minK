using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using mink.Models;
using mink.Services;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace mink.Views
{
    public partial class SettingsWindow : Window
    {
        private readonly AppSettings _current;
        private readonly OllamaClient _ollamaClient;
        public AppSettings? ResultSettings { get; private set; }

        public SettingsWindow() : this(new AppSettings(), new OllamaClient())
        {
        }

        public SettingsWindow(AppSettings current, OllamaClient ollamaClient)
        {
            InitializeComponent();
            _current = current;
            _ollamaClient = ollamaClient;

            BaseUrlBox.Text = current.Ollama.BaseUrl;
            ModelNameBox.Text = current.Ollama.ModelName;
            TemperatureBox.Text = current.Ollama.Temperature.ToString("0.##", CultureInfo.InvariantCulture);

            string ctxStr = current.Ollama.ContextWindow.ToString(CultureInfo.InvariantCulture);
            ContextWindowCombo.SelectedIndex = ctxStr switch
            {
                "4096" => 0,
                "16384" => 2,
                "32768" => 3,
                _ => 1
            };

            string ka = (current.Ollama.KeepAlive ?? "5m").Trim().ToLowerInvariant();
            KeepAliveCombo.SelectedIndex = ka switch
            {
                "2m" => 0,
                "15m" => 2,
                "30m" => 3,
                "0" or "0s" or "0m" => 4,
                _ => 1
            };

            LaunchCoatBtn.IsVisible = FindCoatExecutablePath() != null;
        }

        private static string? FindCoatExecutablePath()
        {
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "minKCoat.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "minK COAT", "minKCoat.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "minK COAT", "minKCoat.exe"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "minK COAT", "minKCoat.exe"))
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path)) return path;
            }
            return null;
        }

        private void OnLaunchCoatClick(object? sender, RoutedEventArgs e)
        {
            string? coatExe = FindCoatExecutablePath();
            if (string.IsNullOrEmpty(coatExe)) return;

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = coatExe,
                    UseShellExecute = true
                });
            }
            catch
            {
            }
        }

        private async void OnUnloadVramClick(object? sender, RoutedEventArgs e)
        {
            string url = OllamaClient.NormalizeBaseUrl(BaseUrlBox.Text ?? "http://localhost:11434");
            string model = (ModelNameBox.Text ?? "").Trim();
            if (string.IsNullOrEmpty(model)) return;

            UnloadVramBtn.IsEnabled = false;
            bool ok = await Task.Run(() => _ollamaClient.UnloadModelFromVramAsync(url, model));
            UnloadVramBtn.IsEnabled = true;

            ConnectionStatusText.IsVisible = true;
            ConnectionStatusText.Foreground = ok
                ? SolidColorBrush.Parse("#3FB950")
                : SolidColorBrush.Parse("#F85149");
            ConnectionStatusText.Text = ok
                ? $"● Unloaded `{model}` from GPU VRAM on {url}."
                : $"● Could not unload `{model}` (verify server connection).";
        }

        private async void OnTestConnectionClick(object? sender, RoutedEventArgs e)
        {
            string url = OllamaClient.NormalizeBaseUrl(BaseUrlBox.Text ?? "http://localhost:11434");
            BaseUrlBox.Text = url;

            TestConnectionBtn.IsEnabled = false;
            ConnectionStatusText.IsVisible = true;
            ConnectionStatusText.Foreground = SolidColorBrush.Parse("#CCCCCC");
            ConnectionStatusText.Text = $"Probing {url} ...";

            var (reachable, models, error) = await Task.Run(() => _ollamaClient.ProbeServerAsync(url));
            TestConnectionBtn.IsEnabled = true;

            if (reachable)
            {
                ConnectionStatusText.Foreground = SolidColorBrush.Parse("#3FB950");
                ConnectionStatusText.Text = models.Count > 0
                    ? $"● Connected! Found {models.Count} model(s) on {url}."
                    : $"● Connected to {url} (no models pulled yet).";

                DiscoveredModelsCombo.ItemsSource = models;
                if (models.Count > 0)
                {
                    string currentModel = (ModelNameBox.Text ?? "").Trim();
                    int matchIdx = models.FindIndex(m => string.Equals(m, currentModel, StringComparison.OrdinalIgnoreCase));
                    DiscoveredModelsCombo.SelectedIndex = matchIdx >= 0 ? matchIdx : 0;
                }
            }
            else
            {
                ConnectionStatusText.Foreground = SolidColorBrush.Parse("#F85149");
                ConnectionStatusText.Text = $"● Unreachable ({error ?? "Check server URL & OLLAMA_HOST=0.0.0.0 for LAN"}).";
            }
        }

        private void OnDiscoveredModelSelected(object? sender, SelectionChangedEventArgs e)
        {
            if (DiscoveredModelsCombo.SelectedItem is string selectedModel && !string.IsNullOrWhiteSpace(selectedModel))
            {
                ModelNameBox.Text = selectedModel;
            }
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            ResultSettings = null;
            Close(false);
        }

        private void OnSaveClick(object? sender, RoutedEventArgs e)
        {
            if (!double.TryParse(TemperatureBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double temp))
            {
                temp = 0.2;
            }
            temp = Math.Clamp(temp, 0.0, 2.0);

            int contextWindow = 8192;
            if (ContextWindowCombo.SelectedItem is ComboBoxItem item &&
                int.TryParse(item.Content?.ToString(), out int parsedCtx))
            {
                contextWindow = parsedCtx;
            }

            string keepAlive = "5m";
            if (KeepAliveCombo.SelectedItem is ComboBoxItem kaItem &&
                !string.IsNullOrWhiteSpace(kaItem.Content?.ToString()))
            {
                keepAlive = kaItem.Content!.ToString()!.Trim();
            }

            string chosenModel = string.IsNullOrWhiteSpace(ModelNameBox.Text) ? "qwen2.5-coder:7b" : ModelNameBox.Text.Trim();
            var updated = _current.Clone();
            if (!string.Equals(chosenModel, _current.Ollama.ModelName, StringComparison.OrdinalIgnoreCase))
            {
                updated.ModelCommissionedUtc ??= new System.Collections.Generic.Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
                updated.ModelCommissionedUtc[chosenModel] = DateTimeOffset.UtcNow;
            }
            updated.Ollama = new OllamaConfig
            {
                BaseUrl = OllamaClient.NormalizeBaseUrl(BaseUrlBox.Text ?? "http://localhost:11434"),
                ModelName = chosenModel,
                Temperature = temp,
                ContextWindow = contextWindow,
                KeepAlive = keepAlive
            };
            ResultSettings = updated;

            Close(true);
        }
    }
}

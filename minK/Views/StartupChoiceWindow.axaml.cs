using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using mink.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace mink.Views
{
    public sealed record StartupDocumentChoiceResult(
        string Mode,
        string BlankTypeKey,
        string CustomFilePath);

    public partial class StartupChoiceWindow : Window
    {
        private readonly List<NewFileTypeOption> _otherTypes;
        private string _chosenCustomPath = "";
        private bool _allowClose;

        public StartupDocumentChoiceResult? Result { get; private set; }

        public StartupChoiceWindow() : this(new AppSettings())
        {
        }

        public StartupChoiceWindow(AppSettings current, bool openedFromPreferences = false)
        {
            InitializeComponent();

            if (openedFromPreferences)
            {
                CancelModalBtn.Content = "Cancel";
                ConfirmModalBtn.Content = "Save Startup Preference";
            }

            _otherTypes = NewFileTypeCatalog.All
                .Where(x => !string.Equals(x.TypeKey, "html", StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var spec in _otherTypes)
            {
                OtherFileTypeCombo.Items.Add($"{spec.Icon}  {spec.DisplayName} ({spec.DefaultExtension})");
            }

            int defaultIdx = _otherTypes.FindIndex(x =>
                string.Equals(x.TypeKey, current.StartupBlankTypeKey, StringComparison.OrdinalIgnoreCase));
            OtherFileTypeCombo.SelectedIndex = defaultIdx >= 0 ? defaultIdx : 0;

            if (!string.IsNullOrWhiteSpace(current.StartupCustomFilePath))
            {
                _chosenCustomPath = current.StartupCustomFilePath;
                UpdateCustomPathLabel();
            }

            string mode = (current.StartupDocumentMode ?? "demo").ToLowerInvariant();
            switch (mode)
            {
                case "blank_html":
                    OptBlankHtmlRadio.IsChecked = true;
                    break;
                case "blank_type":
                    OptBlankOtherRadio.IsChecked = true;
                    break;
                case "custom_file":
                    OptCustomFileRadio.IsChecked = true;
                    break;
                default:
                    OptDemoRadio.IsChecked = true;
                    break;
            }

            SyncEnabledSubControls();
            Closing += OnWindowClosingGuard;
        }

        private void OnWindowClosingGuard(object? sender, WindowClosingEventArgs e)
        {
            // Closing via title-bar X cancels closing the demo tab cleanly rather than bypassing the choice
            if (!_allowClose)
            {
                Result = null;
            }
        }

        private void OnOptionSelectionChanged(object? sender, RoutedEventArgs e)
        {
            SyncEnabledSubControls();
            if (ValidationWarningText != null)
            {
                ValidationWarningText.IsVisible = false;
            }
        }

        private void SyncEnabledSubControls()
        {
            if (OtherFileTypeCombo == null || CustomFileControlsPanel == null) return;
            OtherFileTypeCombo.IsEnabled = OptBlankOtherRadio.IsChecked == true;
            CustomFileControlsPanel.IsEnabled = OptCustomFileRadio.IsChecked == true;
        }

        private async void OnPickCustomFileClick(object? sender, RoutedEventArgs e)
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose Default Startup File — minK",
                AllowMultiple = false,
                FileTypeFilter = new List<FilePickerFileType>
                {
                    FilePickerFileTypes.All
                }
            });

            string? path = files?.FirstOrDefault()?.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path))
            {
                _chosenCustomPath = path;
                ValidationWarningText.IsVisible = false;
                UpdateCustomPathLabel();
            }
        }

        private void OnToggleCreateNewCustomClick(object? sender, RoutedEventArgs e)
        {
            InlineCreatorPanel.IsVisible = !InlineCreatorPanel.IsVisible;
            Height = InlineCreatorPanel.IsVisible ? 595 : 475;
            if (InlineCreatorPanel.IsVisible)
            {
                InlineCreatorTextBox.Focus();
            }
        }

        private async void OnSaveNewStarterFileClick(object? sender, RoutedEventArgs e)
        {
            var saved = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Create & Save Default Startup File — minK",
                SuggestedFileName = "starter.html",
                DefaultExtension = "html",
                FileTypeChoices = new List<FilePickerFileType>
                {
                    new("HTML Document") { Patterns = new[] { "*.html", "*.htm" } },
                    new("Markdown") { Patterns = new[] { "*.md" } },
                    new("Python Script") { Patterns = new[] { "*.py" } },
                    new("JavaScript / TypeScript") { Patterns = new[] { "*.js", "*.ts" } },
                    new("CSS Stylesheet") { Patterns = new[] { "*.css" } },
                    new("Plain Text") { Patterns = new[] { "*.txt" } },
                    FilePickerFileTypes.All
                }
            });

            string? targetPath = saved?.TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(targetPath)) return;

            try
            {
                string? dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
                File.WriteAllText(targetPath, InlineCreatorTextBox.Text ?? "", utf8NoBom);

                _chosenCustomPath = targetPath;
                InlineCreatorPanel.IsVisible = false;
                Height = 475;
                ValidationWarningText.IsVisible = false;
                UpdateCustomPathLabel();
            }
            catch (Exception ex)
            {
                ValidationWarningText.Text = $"Could not save file: {ex.Message}";
                ValidationWarningText.IsVisible = true;
            }
        }

        private void UpdateCustomPathLabel()
        {
            if (string.IsNullOrWhiteSpace(_chosenCustomPath))
            {
                SelectedCustomPathText.Text = "No custom file selected yet.";
                SelectedCustomPathText.Foreground = SolidColorBrush.Parse("#9AA0A6");
            }
            else
            {
                SelectedCustomPathText.Text = $"Selected: {_chosenCustomPath}";
                SelectedCustomPathText.Foreground = SolidColorBrush.Parse("#4ADE80");
                ToolTip.SetTip(SelectedCustomPathText, _chosenCustomPath);
            }
        }

        private void OnCancelCloseDemoClick(object? sender, RoutedEventArgs e)
        {
            Result = null;
            _allowClose = true;
            Close(false);
        }

        private void OnConfirmChoiceClick(object? sender, RoutedEventArgs e)
        {
            string mode = "demo";
            int typeIdx = Math.Clamp(OtherFileTypeCombo.SelectedIndex, 0, Math.Max(0, _otherTypes.Count - 1));
            string blankTypeKey = _otherTypes.Count > 0 ? _otherTypes[typeIdx].TypeKey : "markdown";

            if (OptBlankHtmlRadio.IsChecked == true)
            {
                mode = "blank_html";
            }
            else if (OptBlankOtherRadio.IsChecked == true)
            {
                mode = "blank_type";
            }
            else if (OptCustomFileRadio.IsChecked == true)
            {
                if (string.IsNullOrWhiteSpace(_chosenCustomPath) || !File.Exists(_chosenCustomPath))
                {
                    ValidationWarningText.Text = "Please choose an existing file or click \"Create & Save Now...\" to save one first.";
                    ValidationWarningText.IsVisible = true;
                    return;
                }
                mode = "custom_file";
            }

            Result = new StartupDocumentChoiceResult(mode, blankTypeKey, _chosenCustomPath);
            _allowClose = true;
            Close(true);
        }
    }
}

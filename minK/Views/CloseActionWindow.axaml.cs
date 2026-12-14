using Avalonia.Controls;
using Avalonia.Interactivity;
using System.Collections.Generic;
using System.Linq;

namespace mink.Views
{
    public enum TabCloseUserDecision
    {
        Cancel,
        ProceedWithoutSaving,
        SaveAndProceed
    }

    public partial class CloseActionWindow : Window
    {
        public TabCloseUserDecision Decision { get; private set; } = TabCloseUserDecision.Cancel;

        public CloseActionWindow()
        {
            InitializeComponent();
        }

        public static CloseActionWindow ForCleanLastTabCloseApp()
        {
            var win = new CloseActionWindow
            {
                Title = "Close minK"
            };
            win.HeadingText.Text = "Close minK?";
            win.BodyText.Text = "Closing the only open tab will close minK.";
            win.DiscardBtn.Content = "Close minK";
            win.DiscardBtn.IsDefault = true;
            win.SaveBtn.IsVisible = false;
            return win;
        }

        public static CloseActionWindow ForDirtyLastTabCloseApp(string fileName)
        {
            var win = new CloseActionWindow
            {
                Title = "Unsaved Changes — minK",
                Height = 225
            };
            win.HeadingText.Text = $"Save changes to {fileName} and close minK?";
            win.BodyText.Text = "Your unsaved edits will be lost if you close without saving.";
            win.DiscardBtn.Content = "Close Without Saving";
            win.SaveBtn.Content = "Save & Close minK";
            win.SaveBtn.IsVisible = true;
            win.SaveBtn.IsDefault = true;
            return win;
        }

        public static CloseActionWindow ForDirtySingleTabClose(string fileName)
        {
            var win = new CloseActionWindow
            {
                Title = "Unsaved Changes — minK",
                Height = 215
            };
            win.HeadingText.Text = $"Save changes to {fileName}?";
            win.BodyText.Text = "Your unsaved edits in this tab will be lost if you don't save them.";
            win.DiscardBtn.Content = "Don't Save";
            win.SaveBtn.Content = "Save";
            win.SaveBtn.IsVisible = true;
            win.SaveBtn.IsDefault = true;
            return win;
        }

        public static CloseActionWindow ForMultipleDirtyTabsCloseApp(IReadOnlyList<string> dirtyFileNames)
        {
            if (dirtyFileNames.Count == 1)
            {
                return ForDirtyLastTabCloseApp(dirtyFileNames[0]);
            }

            var win = new CloseActionWindow
            {
                Title = "Unsaved Changes — minK",
                Height = 240
            };
            string previewList = string.Join(", ", dirtyFileNames.Take(4));
            if (dirtyFileNames.Count > 4)
            {
                previewList += $", +{dirtyFileNames.Count - 4} more";
            }
            win.HeadingText.Text = $"Save changes to {dirtyFileNames.Count} modified tabs and close minK?";
            win.BodyText.Text = $"Modified: {previewList}";
            win.DiscardBtn.Content = "Close Without Saving";
            win.SaveBtn.Content = "Save All & Close minK";
            win.SaveBtn.IsVisible = true;
            win.SaveBtn.IsDefault = true;
            return win;
        }

        public static CloseActionWindow ForMissingLinkedFile(string displayReference, string? expectedFullPath)
        {
            var win = new CloseActionWindow
            {
                Title = "Linked File Not Found — minK",
                Height = !string.IsNullOrWhiteSpace(expectedFullPath) ? 245 : 215
            };
            win.HeadingText.Text = $"Linked file not found: {displayReference}";
            win.BodyText.Text = !string.IsNullOrWhiteSpace(expectedFullPath)
                ? $"No file exists at:\n{expectedFullPath}\n\nIt may have been moved, deleted, or not created yet. Create and open a new tab for it?"
                : $"\"{displayReference}\" was not found on disk. Open a new tab for it?";
            win.DiscardBtn.IsVisible = false;
            win.SaveBtn.Content = "Create & Open";
            win.SaveBtn.IsVisible = true;
            win.SaveBtn.IsDefault = true;
            return win;
        }

        private void OnCancelClick(object? sender, RoutedEventArgs e)
        {
            Decision = TabCloseUserDecision.Cancel;
            Close(false);
        }

        private void OnDiscardOrCloseClick(object? sender, RoutedEventArgs e)
        {
            Decision = TabCloseUserDecision.ProceedWithoutSaving;
            Close(true);
        }

        private void OnSaveAndProceedClick(object? sender, RoutedEventArgs e)
        {
            Decision = TabCloseUserDecision.SaveAndProceed;
            Close(true);
        }
    }
}

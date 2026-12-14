using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using mink.Services;
using System.Collections.Generic;
using System.Linq;

namespace mink.Views
{
    public partial class DuplicateBase64Window : Window
    {
        public DuplicateBase64ResolutionMode SelectedMode { get; private set; } =
            DuplicateBase64ResolutionMode.DeduplicateInFile;

        public DuplicateBase64Window() : this(new List<DuplicatedBase64AssetNotice>(), "html")
        {
        }

        public DuplicateBase64Window(IReadOnlyList<DuplicatedBase64AssetNotice> notices, string documentLanguage)
        {
            InitializeComponent();

            long totalAddedChars = notices.Sum(n => n.AddedRawChars);
            double addedKb = totalAddedChars / 1024.0;
            string weightLabel = addedKb >= 1024.0
                ? $"{addedKb / 1024.0:F2} MB"
                : $"{addedKb:F1} KB";

            string dedupHint = (documentLanguage ?? "html").ToLowerInvariant() switch
            {
                "markdown" => "Markdown reference-style definitions ([id]: <data:...>)",
                "css" or "scss" or "less" => "CSS :root custom property (--mink-asset-*)",
                _ => "a single in-file Base64 map hydrated across references"
            };

            SummaryTextBlock.Text =
                $"The agent repeated {notices.Count} inline Base64 asset(s), which would add ~{weightLabel} of duplicate text if inlined raw. " +
                $"\"Deduplicate In-File\" keeps a single self-contained file using {dedupHint}.";

            foreach (var n in notices.Take(4))
            {
                AssetDetailsPanel.Children.Add(new TextBlock
                {
                    Text = $"• Asset #{n.Entry.Index} ({n.Entry.MimeType}, {n.Entry.FormattedSize}) — {n.BeforeCount} → {n.AfterCount} occurrences (+{n.AddedRawChars / 1024.0:F1} KB raw)",
                    FontSize = 11.5,
                    Foreground = SolidColorBrush.Parse("#9CDCFE"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
            }
        }

        private void OnDeduplicateInFileClick(object? sender, RoutedEventArgs e)
        {
            SelectedMode = DuplicateBase64ResolutionMode.DeduplicateInFile;
            Close(true);
        }

        private void OnExtractExternalClick(object? sender, RoutedEventArgs e)
        {
            SelectedMode = DuplicateBase64ResolutionMode.ExtractToExternalFile;
            Close(true);
        }

        private void OnInlineFullClick(object? sender, RoutedEventArgs e)
        {
            SelectedMode = DuplicateBase64ResolutionMode.InlineFullCopies;
            Close(true);
        }
    }
}

using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace mink.Models
{
    public class DocumentTab : ObservableObject
    {
        public const int SvgCollapseMinChars = 257; // Strictly more than 256 characters (> 256)

        private string _title = "index.html";
        private string? _filePath;
        private string _content = "";
        private string _savedContent = "";
        private string _language = "html";
        private bool _isDirty;
        private int _pendingHunkCount;
        private string? _activeTurnId;
        private int _cursorLine = 1;
        private int _cursorColumn = 1;
        private int _base64BlobCount;
        private int _base64CollapsedCount;
        private int _collapsibleSvgCount;

        private static readonly Regex Base64DataUriRegex = new(
            @"data:(?:[a-zA-Z0-9.+\-\/]+(?:\s*;\s*[a-zA-Z0-9\-=+.]+)*)?\s*;\s*base64,\s*[A-Za-z0-9+\/=_-]{9,}",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex NonBase64SvgDataUriHeaderRegex = new(
            @"data:image\/svg\+xml(?:\s*;[a-zA-Z0-9\-=+.]+)*\s*,",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public string Id { get; } = Guid.NewGuid().ToString("N");

        public string Title
        {
            get => _title;
            set
            {
                if (SetProperty(ref _title, value))
                {
                    OnPropertyChanged(nameof(DisplayTitle));
                    OnPropertyChanged(nameof(FileIcon));
                    OnPropertyChanged(nameof(SwitcherSubtitle));
                }
            }
        }

        public string DisplayTitle => _isDirty ? $"{_title} ●" : _title;

        public string FileIcon => NewFileTypeCatalog.GetFileIcon(_filePath ?? _title, _language);

        public string SwitcherSubtitle
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(_filePath))
                {
                    string dir = Path.GetDirectoryName(_filePath) ?? "";
                    string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(home) && dir.StartsWith(home, StringComparison.OrdinalIgnoreCase))
                    {
                        dir = "~" + dir[home.Length..];
                    }
                    if (dir.Length > 38)
                    {
                        dir = "…" + dir[^37..];
                    }
                    return string.IsNullOrEmpty(dir) ? LanguageDisplay : $"{dir} • {LanguageDisplay}";
                }
                return $"Unsaved • {LanguageDisplay}";
            }
        }

        public string? FilePath
        {
            get => _filePath;
            set
            {
                if (SetProperty(ref _filePath, value))
                {
                    OnPropertyChanged(nameof(FileIcon));
                    OnPropertyChanged(nameof(SwitcherSubtitle));
                }
            }
        }

        public string Content
        {
            get => _content;
            set
            {
                if (SetProperty(ref _content, value))
                {
                    IsDirty = _content != _savedContent;
                }
            }
        }

        public string SavedContent
        {
            get => _savedContent;
            set
            {
                if (SetProperty(ref _savedContent, value))
                {
                    IsDirty = _content != _savedContent;
                }
            }
        }

        public string Language
        {
            get => _language;
            set
            {
                if (SetProperty(ref _language, value))
                {
                    OnPropertyChanged(nameof(LanguageDisplay));
                    OnPropertyChanged(nameof(FileIcon));
                    OnPropertyChanged(nameof(SwitcherSubtitle));
                }
            }
        }

        public string LanguageDisplay => _language switch
        {
            "html" => "HTML",
            "css" => "CSS",
            "scss" => "SCSS",
            "less" => "Less",
            "javascript" => "JavaScript",
            "typescript" => "TypeScript",
            "python" => "Python",
            "json" => "JSON",
            "markdown" => "Markdown",
            "xml" => "XML / SVG",
            "yaml" => "YAML",
            "shell" => "Shell",
            "powershell" => "PowerShell",
            "bat" => "Batch",
            "ini" => "Config / INI",
            "sql" => "SQL",
            "csharp" => "C#",
            "cpp" => "C / C++",
            "rust" => "Rust",
            "go" => "Go",
            "lua" => "Lua",
            "java" => "Java",
            "kotlin" => "Kotlin",
            "swift" => "Swift",
            "dart" => "Dart",
            "php" => "PHP",
            "ruby" => "Ruby",
            "wgsl" => "WGSL",
            "graphql" => "GraphQL",
            "dockerfile" => "Dockerfile",
            _ => "Plain Text"
        };

        public bool IsDirty
        {
            get => _isDirty;
            set
            {
                if (SetProperty(ref _isDirty, value))
                {
                    OnPropertyChanged(nameof(DisplayTitle));
                }
            }
        }

        public int PendingHunkCount
        {
            get => _pendingHunkCount;
            set
            {
                if (SetProperty(ref _pendingHunkCount, value))
                {
                    OnPropertyChanged(nameof(HasPendingDiffs));
                }
            }
        }

        public bool HasPendingDiffs => _pendingHunkCount > 0;

        public string? ActiveTurnId
        {
            get => _activeTurnId;
            set => SetProperty(ref _activeTurnId, value);
        }

        public int CursorLine
        {
            get => _cursorLine;
            set => SetProperty(ref _cursorLine, value);
        }

        public int CursorColumn
        {
            get => _cursorColumn;
            set => SetProperty(ref _cursorColumn, value);
        }

        public int Base64BlobCount
        {
            get => _base64BlobCount;
            set => SetProperty(ref _base64BlobCount, value);
        }

        public int Base64CollapsedCount
        {
            get => _base64CollapsedCount;
            set => SetProperty(ref _base64CollapsedCount, value);
        }

        public int CollapsibleSvgCount
        {
            get => _collapsibleSvgCount;
            set => SetProperty(ref _collapsibleSvgCount, value);
        }

        /// <summary>
        /// Marks untouched initial tabs created on startup so opening a file replaces them cleanly.
        /// </summary>
        public bool IsStarterWelcomeTab { get; set; }

        /// <summary>
        /// Marks specifically the starter demo HTML tab (not its companion CSS/JS tabs) so closing it
        /// prompts the user to choose their preferred startup document behavior if not yet configured.
        /// </summary>
        public bool IsStarterDemoHtml { get; set; }

        /// <summary>
        /// Optional backing directory on disk for unsaved starter workspace tabs so linked companions
        /// (e.g. style.css, script.js) resolve from disk when closed in the editor unless moved/deleted.
        /// </summary>
        public string? CompanionBaseDirectory { get; set; }

        public string? EffectiveDirectory =>
            !string.IsNullOrEmpty(_filePath)
                ? Path.GetDirectoryName(_filePath)
                : CompanionBaseDirectory;

        public bool IsDirectlyPreviewable =>
            _language is "html" or "markdown" ||
            (_language == "xml" && _title.EndsWith(".svg", StringComparison.OrdinalIgnoreCase));

        public bool IsWebCompanion =>
            _language is "css" or "scss" or "less" or "javascript" or "typescript";

        public static int CountBase64Embeds(string? text)
        {
            if (string.IsNullOrEmpty(text) || text.IndexOf("base64,", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return 0;
            }
            return Base64DataUriRegex.Matches(text).Count;
        }

        public static int CountCollapsibleSvgEmbeds(string? text)
        {
            CountCollapsibleEmbeds(text, out _, out int svgCount);
            return svgCount;
        }

        public static int CountCollapsibleEmbeds(string? text, out int base64Count, out int svgCount)
        {
            base64Count = 0;
            svgCount = 0;
            if (string.IsNullOrEmpty(text))
            {
                return 0;
            }

            var candidates = new List<(bool IsSvg, int Start, int End)>();

            if (text.IndexOf("base64,", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                foreach (Match m in Base64DataUriRegex.Matches(text))
                {
                    candidates.Add((false, m.Index, m.Index + m.Length));
                }
            }

            if (text.Length >= SvgCollapseMinChars &&
                text.IndexOf("svg", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                CollectCollapsibleSvgRanges(text, candidates);
            }

            if (candidates.Count == 0)
            {
                return 0;
            }

            candidates.Sort((a, b) =>
            {
                int cmp = a.Start.CompareTo(b.Start);
                return cmp != 0 ? cmp : b.End.CompareTo(a.End);
            });

            int lastAcceptedEnd = -1;
            foreach (var item in candidates)
            {
                if (item.Start >= lastAcceptedEnd)
                {
                    if (item.IsSvg) svgCount++;
                    else base64Count++;
                    lastAcceptedEnd = item.End;
                }
            }

            return base64Count + svgCount;
        }

        public void RefreshCollapsibleEmbedCounts()
        {
            int total = CountCollapsibleEmbeds(_content, out _, out int svgCount);
            Base64BlobCount = total;
            CollapsibleSvgCount = svgCount;
        }

        private static bool IsSvgTagBoundaryChar(char ch) =>
            ch is ' ' or '\t' or '\r' or '\n' or '>' or '/';

        private static int FindTagCloseGtRespectingQuotes(string text, int startAfterTagName)
        {
            char quote = '\0';
            for (int p = startAfterTagName; p < text.Length; p++)
            {
                char ch = text[p];
                if (quote != '\0')
                {
                    if (ch == quote) quote = '\0';
                }
                else if (ch is '"' or '\'')
                {
                    quote = ch;
                }
                else if (ch == '>')
                {
                    return p;
                }
            }
            return -1;
        }

        private static void CollectCollapsibleSvgRanges(string text, List<(bool IsSvg, int Start, int End)> candidates)
        {
            int i = 0;
            while (i < text.Length)
            {
                if (text[i] == '<' && i + 4 <= text.Length &&
                    string.CompareOrdinal(text, i, "<!--", 0, 4) == 0)
                {
                    int commentEnd = text.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    if (commentEnd < 0) break;
                    i = commentEnd + 3;
                    continue;
                }

                if (text[i] == '<' && i + 4 < text.Length &&
                    string.Compare(text, i, "<svg", 0, 4, StringComparison.OrdinalIgnoreCase) == 0 &&
                    IsSvgTagBoundaryChar(text[i + 4]))
                {
                    int gtIdx = FindTagCloseGtRespectingQuotes(text, i + 4);
                    if (gtIdx < 0) break;
                    int openTagEnd = gtIdx + 1;

                    int prevNonWs = gtIdx - 1;
                    while (prevNonWs > i + 3 && text[prevNonWs] is ' ' or '\t')
                    {
                        prevNonWs--;
                    }

                    if (text[prevNonWs] == '/')
                    {
                        int totalLen = openTagEnd - i;
                        if (totalLen >= SvgCollapseMinChars)
                        {
                            candidates.Add((true, i, openTagEnd));
                        }
                        i = openTagEnd;
                        continue;
                    }

                    int depth = 1;
                    int scan = openTagEnd;
                    int closeTagStart = -1;
                    int closeTagEnd = -1;

                    while (scan < text.Length && depth > 0)
                    {
                        if (text[scan] == '<')
                        {
                            if (scan + 4 <= text.Length &&
                                string.CompareOrdinal(text, scan, "<!--", 0, 4) == 0)
                            {
                                int cEnd = text.IndexOf("-->", scan + 4, StringComparison.Ordinal);
                                if (cEnd < 0)
                                {
                                    scan = text.Length;
                                    break;
                                }
                                scan = cEnd + 3;
                                continue;
                            }

                            if (scan + 5 < text.Length &&
                                string.Compare(text, scan, "</svg", 0, 5, StringComparison.OrdinalIgnoreCase) == 0)
                            {
                                int p = scan + 5;
                                while (p < text.Length && text[p] is ' ' or '\t' or '\r' or '\n')
                                {
                                    p++;
                                }
                                if (p < text.Length && text[p] == '>')
                                {
                                    depth--;
                                    if (depth == 0)
                                    {
                                        closeTagStart = scan;
                                        closeTagEnd = p + 1;
                                        break;
                                    }
                                    scan = p + 1;
                                    continue;
                                }
                            }
                            else if (scan + 4 < text.Length &&
                                     string.Compare(text, scan, "<svg", 0, 4, StringComparison.OrdinalIgnoreCase) == 0 &&
                                     IsSvgTagBoundaryChar(text[scan + 4]))
                            {
                                int innerGt = FindTagCloseGtRespectingQuotes(text, scan + 4);
                                if (innerGt < 0)
                                {
                                    scan = text.Length;
                                    break;
                                }
                                int innerPrev = innerGt - 1;
                                while (innerPrev > scan + 3 && text[innerPrev] is ' ' or '\t')
                                {
                                    innerPrev--;
                                }
                                if (text[innerPrev] != '/')
                                {
                                    depth++;
                                }
                                scan = innerGt + 1;
                                continue;
                            }
                        }
                        scan++;
                    }

                    if (depth == 0 && closeTagStart >= openTagEnd)
                    {
                        int totalLen = closeTagEnd - i;
                        if (totalLen >= SvgCollapseMinChars && (closeTagStart - openTagEnd) >= 5)
                        {
                            candidates.Add((true, i, closeTagEnd));
                        }
                        i = closeTagEnd;
                        continue;
                    }

                    i = openTagEnd;
                    continue;
                }

                i++;
            }

            foreach (Match sm in NonBase64SvgDataUriHeaderRegex.Matches(text))
            {
                string header = sm.Value;
                if (header.IndexOf("base64", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    Regex.IsMatch(header, @";\s*base64\s*,$", RegexOptions.IgnoreCase))
                {
                    continue;
                }

                int declStart = sm.Index;
                int payloadStart = declStart + sm.Length;
                int bIdx = declStart - 1;
                while (bIdx >= 0 && text[bIdx] is ' ' or '\t')
                {
                    bIdx--;
                }
                char charBefore = bIdx >= 0 ? text[bIdx] : '\0';
                int p = payloadStart;

                if (charBefore is '"' or '\'' or '`')
                {
                    while (p < text.Length && text[p] != charBefore)
                    {
                        if (text[p] == '\\' && p + 1 < text.Length)
                        {
                            p += 2;
                            continue;
                        }
                        if (charBefore is '"' or '\'' && text[p] is '\r' or '\n')
                        {
                            break;
                        }
                        p++;
                    }
                }
                else if (charBefore == '(')
                {
                    while (p < text.Length && text[p] != ')' && text[p] is not '\r' and not '\n')
                    {
                        p++;
                    }
                }
                else
                {
                    while (p < text.Length && text[p] is not (' ' or '\t' or '\r' or '\n' or '"' or '\'' or ')' or '>'))
                    {
                        p++;
                    }
                }

                int totalLen = p - declStart;
                int fourthEnd = payloadStart + 4;
                if (totalLen >= SvgCollapseMinChars && fourthEnd < p && (p - fourthEnd) >= 5)
                {
                    candidates.Add((true, declStart, p));
                }
            }
        }

        public static DocumentTab FromDisk(string filePath)
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs, detectEncodingFromByteOrderMarks: true);
            string text = sr.ReadToEnd();

            var tab = new DocumentTab
            {
                FilePath = filePath,
                Title = Path.GetFileName(filePath),
                _savedContent = text,
                _content = text,
                _isDirty = false
            };
            tab.DetectLanguage(filePath);
            tab._base64BlobCount = CountCollapsibleEmbeds(text, out _, out int svgCount);
            tab._collapsibleSvgCount = svgCount;
            return tab;
        }

        public static DocumentTab ForNewPath(string filePath)
        {
            var tab = new DocumentTab
            {
                FilePath = filePath,
                Title = Path.GetFileName(filePath),
                _savedContent = "",
                _content = "",
                _isDirty = false
            };
            tab.DetectLanguage(filePath);
            return tab;
        }

        public void MarkSaved(string? newPath = null)
        {
            if (!string.IsNullOrEmpty(newPath))
            {
                FilePath = newPath;
                Title = Path.GetFileName(newPath);
                DetectLanguage(newPath);
            }
            SavedContent = Content;
            IsDirty = false;
        }

        public void DetectLanguage(string pathOrName)
        {
            string fileName = Path.GetFileName(pathOrName);
            if (string.Equals(fileName, "Dockerfile", StringComparison.OrdinalIgnoreCase))
            {
                Language = "dockerfile";
                return;
            }

            string extension = Path.GetExtension(pathOrName).ToLowerInvariant();
            Language = extension switch
            {
                ".html" or ".htm" or ".xhtml" => "html",
                ".css" => "css",
                ".scss" => "scss",
                ".less" => "less",
                ".js" or ".mjs" or ".cjs" or ".jsx" => "javascript",
                ".ts" or ".tsx" => "typescript",
                ".py" or ".pyw" => "python",
                ".json" or ".jsonc" or ".webmanifest" => "json",
                ".md" or ".markdown" => "markdown",
                ".xml" or ".svg" or ".csproj" or ".props" or ".targets" or ".axaml" or ".xaml" => "xml",
                ".yaml" or ".yml" => "yaml",
                ".sh" or ".bash" or ".zsh" => "shell",
                ".ps1" or ".psm1" or ".psd1" => "powershell",
                ".bat" or ".cmd" => "bat",
                ".ini" or ".cfg" or ".conf" or ".toml" or ".env" or ".editorconfig" => "ini",
                ".sql" => "sql",
                ".cs" => "csharp",
                ".c" or ".h" or ".cpp" or ".cxx" or ".cc" or ".hpp" or ".hxx" => "cpp",
                ".rs" => "rust",
                ".go" => "go",
                ".lua" => "lua",
                ".java" => "java",
                ".kt" or ".kts" => "kotlin",
                ".swift" => "swift",
                ".dart" => "dart",
                ".php" => "php",
                ".rb" => "ruby",
                ".wgsl" => "wgsl",
                ".graphql" or ".gql" => "graphql",
                _ => "plaintext"
            };
        }
    }
}

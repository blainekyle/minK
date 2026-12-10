using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace mink.Models
{
    public class DocumentTab : ObservableObject
    {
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

        private static readonly Regex Base64DataUriRegex = new(
            @"data:(?:[a-zA-Z0-9.+\-\/]+(?:\s*;\s*[a-zA-Z0-9\-=+.]+)*)?\s*;\s*base64,\s*[A-Za-z0-9+\/=_-]{9,}",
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
            tab._base64BlobCount = CountBase64Embeds(text);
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

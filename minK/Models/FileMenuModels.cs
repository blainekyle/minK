using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace mink.Models
{
    public enum ThermalHeatLevel
    {
        Cool,
        Warm,
        Hot
    }

    public sealed record NewFileTypeOption(
        string TypeKey,
        string DisplayName,
        string DefaultExtension,
        string MonacoLanguage,
        string Icon,
        int DefaultRank,
        int UsageCount = 0);

    public sealed record RecentFileMenuEntry(
        string FullPath,
        string FileName,
        string DirectoryDisplay,
        string Icon);

    public sealed record RecentlyClosedTabRecord(
        string Id,
        string Title,
        string? FilePath,
        string Language,
        string LastContentSnapshot,
        DateTimeOffset ClosedAtUtc,
        string? CompanionBaseDirectory = null)
    {
        public string Icon => NewFileTypeCatalog.GetFileIcon(FilePath ?? Title, Language);

        public string FormatSubtitle(DateTimeOffset nowUtc)
        {
            string loc = !string.IsNullOrWhiteSpace(FilePath)
                ? (Path.GetDirectoryName(FilePath) ?? Language.ToUpperInvariant())
                : $"Unsaved {Language}";

            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home) && loc.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            {
                loc = "~" + loc[home.Length..];
            }
            if (loc.Length > 34)
            {
                loc = "…" + loc[^33..];
            }

            return $"{loc} • {FormatRelativeAge(nowUtc - ClosedAtUtc)}";
        }

        public static string FormatRelativeAge(TimeSpan age)
        {
            if (age.TotalSeconds < 45) return "just now";
            if (age.TotalMinutes < 60) return $"{Math.Max(1, (int)age.TotalMinutes)}m ago";
            if (age.TotalHours < 24) return $"{Math.Max(1, (int)age.TotalHours)}h ago";
            return $"{Math.Max(1, (int)age.TotalDays)}d ago";
        }
    }

    public static class NewFileTypeCatalog
    {
        public static readonly IReadOnlyList<NewFileTypeOption> All = new List<NewFileTypeOption>
        {
            new("html",       "HTML Document",    ".html",     "html",       "🌐", 1),
            new("markdown",   "Markdown",         ".md",       "markdown",   "📝", 2),
            new("css",        "CSS Stylesheet",   ".css",      "css",        "🎨", 3),
            new("javascript", "JavaScript",       ".js",       "javascript", "⚡", 4),
            new("typescript", "TypeScript",       ".ts",       "typescript", "🔷", 5),
            new("python",     "Python",           ".py",       "python",     "🐍", 6),
            new("json",       "JSON",             ".json",     "json",       "{ }", 7),
            new("svg",        "SVG Vector",       ".svg",      "xml",        "✒",  8),
            new("plaintext",  "Plain Text",       ".txt",      "plaintext",  "📄", 9),
            new("csharp",     "C#",               ".cs",       "csharp",     "♯",  10),
            new("cpp",        "C / C++",          ".cpp",      "cpp",        "⚙",  11),
            new("rust",       "Rust",             ".rs",       "rust",       "🦀", 12),
            new("go",         "Go",               ".go",       "go",         "🐹", 13),
            new("lua",        "Lua",              ".lua",      "lua",        "🌙", 14),
            new("yaml",       "YAML",             ".yaml",     "yaml",       "📋", 15),
            new("sql",        "SQL",              ".sql",      "sql",        "🗄", 16),
            new("powershell", "PowerShell",       ".ps1",      "powershell", "🐚", 17),
            new("shell",      "Shell Script",     ".sh",       "shell",      "$",  18),
            new("xml",        "XML",              ".xml",      "xml",        "🏷", 19),
            new("scss",       "SCSS Stylesheet",  ".scss",     "scss",       "🎨", 20),
            new("less",       "Less Stylesheet",  ".less",     "less",       "🎨", 21),
            new("java",       "Java",             ".java",     "java",       "☕", 22),
            new("kotlin",     "Kotlin",           ".kt",       "kotlin",     "🟣", 23),
            new("swift",      "Swift",            ".swift",    "swift",      "🦅", 24),
            new("dart",       "Dart",             ".dart",     "dart",       "🎯", 25),
            new("php",        "PHP",              ".php",      "php",        "🐘", 26),
            new("ruby",       "Ruby",             ".rb",       "ruby",       "💎", 27),
            new("wgsl",       "WGSL Shader",      ".wgsl",     "wgsl",       "🔺", 28),
            new("graphql",    "GraphQL",          ".graphql",  "graphql",    "◈",  29),
            new("ini",        "Config / INI",     ".ini",      "ini",        "🔧", 30),
            new("bat",        "Batch Script",     ".bat",      "bat",        "▣",  31),
            new("dockerfile", "Dockerfile",       "Dockerfile","dockerfile", "🐳", 32)
        };

        public static IReadOnlyList<NewFileTypeOption> GetOrdered(IReadOnlyDictionary<string, int>? usageCounts)
        {
            return All
                .Select(spec =>
                {
                    int total = 0;
                    if (usageCounts != null)
                    {
                        foreach (var kvp in usageCounts)
                        {
                            if (string.Equals(kvp.Key, spec.TypeKey, StringComparison.OrdinalIgnoreCase) && kvp.Value > 0)
                            {
                                total += kvp.Value;
                            }
                        }
                    }
                    return spec with { UsageCount = total };
                })
                .OrderByDescending(x => x.UsageCount)
                .ThenBy(x => x.DefaultRank)
                .ToList();
        }

        public static NewFileTypeOption ResolveByKeyOrDefault(
            string? typeKey,
            IReadOnlyDictionary<string, int>? usageCounts = null)
        {
            if (!string.IsNullOrWhiteSpace(typeKey))
            {
                var exact = All.FirstOrDefault(x =>
                    string.Equals(x.TypeKey, typeKey.Trim(), StringComparison.OrdinalIgnoreCase));
                if (exact != null)
                {
                    return exact;
                }
            }

            return GetOrdered(usageCounts)[0];
        }

        public static string InferTypeKey(string? pathOrTitle, string? monacoLanguage = null)
        {
            string fileName = !string.IsNullOrWhiteSpace(pathOrTitle) ? Path.GetFileName(pathOrTitle) : "";
            if (string.Equals(fileName, "Dockerfile", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(monacoLanguage, "dockerfile", StringComparison.OrdinalIgnoreCase))
            {
                return "dockerfile";
            }

            string ext = !string.IsNullOrWhiteSpace(fileName) ? Path.GetExtension(fileName).ToLowerInvariant() : "";
            if (ext == ".svg")
            {
                return "svg";
            }

            if (!string.IsNullOrWhiteSpace(monacoLanguage))
            {
                string normLang = monacoLanguage.Trim().ToLowerInvariant();
                if (All.Any(x => string.Equals(x.TypeKey, normLang, StringComparison.OrdinalIgnoreCase)))
                {
                    return normLang;
                }
            }

            var tab = new DocumentTab();
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                tab.DetectLanguage(fileName);
                if (All.Any(x => string.Equals(x.TypeKey, tab.Language, StringComparison.OrdinalIgnoreCase)))
                {
                    return tab.Language;
                }
            }

            return "plaintext";
        }

        public static string GetFileIcon(string? pathOrTitle, string? monacoLanguage = null)
        {
            string key = InferTypeKey(pathOrTitle, monacoLanguage);
            var match = All.FirstOrDefault(x => string.Equals(x.TypeKey, key, StringComparison.OrdinalIgnoreCase));
            return match?.Icon ?? "📄";
        }
    }
}

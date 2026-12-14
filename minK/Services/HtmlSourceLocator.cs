using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;

namespace mink.Services
{
    /// <summary>
    /// Locates the corresponding source code lines in an HTML document from inspected preview elements.
    /// </summary>
    public static class HtmlSourceLocator
    {
        public sealed class InspectTarget
        {
            public string TagName { get; set; } = "";
            public string? Id { get; set; }
            public List<string> Classes { get; set; } = new();
            public Dictionary<string, string> Attributes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
            public string? TextSnippet { get; set; }
            public string? OuterHtml { get; set; }
            public int? SourceLine { get; set; }
        }

        public static (int Line, int Column)? FindBestMatch(string sourceCode, InspectTarget target)
        {
            if (string.IsNullOrWhiteSpace(sourceCode) || target == null)
            {
                return null;
            }

            string[] lines = sourceCode.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

            // 0. Direct source line mapping (e.g., Markdown preview elements carrying data-source-line)
            if (target.SourceLine.HasValue && target.SourceLine.Value >= 1 && target.SourceLine.Value <= lines.Length)
            {
                int lineIdx = target.SourceLine.Value - 1;
                int firstNonSpace = 0;
                while (firstNonSpace < lines[lineIdx].Length && char.IsWhiteSpace(lines[lineIdx][firstNonSpace]))
                {
                    firstNonSpace++;
                }
                return (target.SourceLine.Value, firstNonSpace + 1);
            }

            if (string.IsNullOrWhiteSpace(target.TagName))
            {
                return null;
            }
            string tagLower = target.TagName.Trim().ToLowerInvariant();

            // 1. If target has an ID, match tag with that ID attribute
            if (!string.IsNullOrWhiteSpace(target.Id))
            {
                string idPattern = $@"(?i)<\s*{Regex.Escape(tagLower)}\b[^>]*\bid\s*=\s*[""']\s*{Regex.Escape(target.Id.Trim())}\s*[""']";
                var match = SearchLinesWithRegex(lines, idPattern);
                if (match.HasValue) return match;

                // Fallback: match any tag with that ID
                string anyIdPattern = $@"(?i)<\s*[a-zA-Z0-9\-]+\b[^>]*\bid\s*=\s*[""']\s*{Regex.Escape(target.Id.Trim())}\s*[""']";
                match = SearchLinesWithRegex(lines, anyIdPattern);
                if (match.HasValue) return match;
            }

            // 2. If target has distinctive attributes (e.g. data-*, name, href, src, type)
            if (target.Attributes != null && target.Attributes.Count > 0)
            {
                foreach (var kvp in target.Attributes)
                {
                    string attrName = kvp.Key.Trim();
                    string attrVal = kvp.Value.Trim();
                    if (string.IsNullOrWhiteSpace(attrName) || string.IsNullOrWhiteSpace(attrVal) || attrName.Equals("class", StringComparison.OrdinalIgnoreCase) || attrName.Equals("style", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    // Resolve virtualized preview Base64 URLs (https://mink.b64/p-<hash>-<prefix4>.<ext>) back to data:...;base64,<prefix4>
                    var b64PreviewMatch = Regex.Match(attrVal, @"^https?://mink\.b64/p-[0-9a-f]+-([a-z0-9]{1,4})\.[a-z0-9]+$", RegexOptions.IgnoreCase);
                    if (b64PreviewMatch.Success)
                    {
                        string prefix4 = b64PreviewMatch.Groups[1].Value;
                        string b64AttrPattern = $@"(?i)<\s*{Regex.Escape(tagLower)}\b[^>]*\b{Regex.Escape(attrName)}\s*=\s*[""']\s*data:[^""']*;\s*base64,\s*{Regex.Escape(prefix4)}";
                        var b64LineMatch = SearchLinesWithRegex(lines, b64AttrPattern);
                        if (b64LineMatch.HasValue) return b64LineMatch;
                    }

                    string attrPattern = $@"(?i)<\s*{Regex.Escape(tagLower)}\b[^>]*\b{Regex.Escape(attrName)}\s*=\s*[""']\s*{Regex.Escape(attrVal)}\s*[""']";
                    var match = SearchLinesWithRegex(lines, attrPattern);
                    if (match.HasValue) return match;
                }
            }

            // 3. Match tag with classes
            if (target.Classes != null && target.Classes.Count > 0)
            {
                // Try matching with the primary / first non-empty class
                foreach (var cls in target.Classes)
                {
                    string c = cls.Trim();
                    if (string.IsNullOrWhiteSpace(c)) continue;

                    string classPattern = $@"(?i)<\s*{Regex.Escape(tagLower)}\b[^>]*\bclass\s*=\s*[""'][^""']*\b{Regex.Escape(c)}\b[^""']*[""']";
                    var match = SearchLinesWithRegex(lines, classPattern);
                    if (match.HasValue) return match;
                }
            }

            // 4. Match tag with text snippet
            if (!string.IsNullOrWhiteSpace(target.TextSnippet))
            {
                string snippet = target.TextSnippet.Trim();
                if (snippet.Length > 40)
                {
                    snippet = snippet.Substring(0, 40).Trim();
                }

                if (snippet.Length >= 3)
                {
                    for (int i = 0; i < lines.Length; i++)
                    {
                        int textIdx = lines[i].IndexOf(snippet, StringComparison.OrdinalIgnoreCase);
                        if (textIdx >= 0)
                        {
                            // If this line contains the tag as well, return it
                            int tagIdx = lines[i].IndexOf("<" + tagLower, StringComparison.OrdinalIgnoreCase);
                            if (tagIdx >= 0)
                            {
                                return (i + 1, tagIdx + 1);
                            }

                            // Look backwards a few lines for the opening tag
                            for (int back = i; back >= Math.Max(0, i - 10); back--)
                            {
                                int backTagIdx = lines[back].IndexOf("<" + tagLower, StringComparison.OrdinalIgnoreCase);
                                if (backTagIdx >= 0)
                                {
                                    return (back + 1, backTagIdx + 1);
                                }
                            }

                            // Otherwise return the line with the text snippet
                            return (i + 1, textIdx + 1);
                        }
                    }
                }
            }

            // 5. Match by exact opening tag (first occurrence of <tag)
            string tagOnlyPattern = $@"(?i)<\s*{Regex.Escape(tagLower)}(\s|>|/)";
            var tagMatch = SearchLinesWithRegex(lines, tagOnlyPattern);
            if (tagMatch.HasValue) return tagMatch;

            return null;
        }

        private static (int Line, int Column)? SearchLinesWithRegex(string[] lines, string regexPattern)
        {
            var rx = new Regex(regexPattern, RegexOptions.IgnoreCase);
            for (int i = 0; i < lines.Length; i++)
            {
                var match = rx.Match(lines[i]);
                if (match.Success)
                {
                    return (i + 1, match.Index + 1);
                }
            }
            return null;
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace mink.Services
{
    public sealed class RawChatCodeBlock
    {
        public int Index { get; init; }
        public string Language { get; init; } = "txt";
        public string Code { get; init; } = "";
        public string PrecedingContext { get; init; } = "";
    }

    public sealed class ChatSnippetRecord
    {
        public string FileName { get; set; } = "";
        public string Language { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string GroupId { get; set; } = "";
        public int BlockIndex { get; set; }
        public List<string> VirtualAliases { get; set; } = new();
        public string? LinkedHostHtmlFileName { get; set; }
        public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    public sealed class ChatSnippetGroupRecord
    {
        public string GroupId { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string? PrimaryHtmlFileName { get; set; }
        public List<string> MemberFileNames { get; set; } = new();
        public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    }

    public sealed class ChatSnippetManifestRoot
    {
        public int SchemaVersion { get; set; } = 1;
        public Dictionary<string, ChatSnippetRecord> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, ChatSnippetGroupRecord> Groups { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public sealed record ResolvedCompanionSnippet(
        string DiskFullPath,
        string DiskFileName,
        string NormalizedLanguage,
        IReadOnlyList<string> VirtualAliases);

    /// <summary>
    /// Maintains an external relational metadata table (snippets-manifest.json) alongside temporary
    /// chat snippet files in %LOCALAPPDATA%\minK\ChatSnippets.
    /// Allows minK to link HTML, JS, and CSS snippets generated in the same minK Chat response or
    /// conversation session (even when JS/CSS snippets lack filenames or remain unopened on disk)
    /// without risking filename collisions across separate chat sessions.
    /// </summary>
    public static class ChatSnippetManifestService
    {
        public const string ManifestFileName = "snippets-manifest.json";

        private static readonly Regex HtmlScriptSrcRegex = new(
            @"<script\b[^>]*\bsrc\s*=\s*[""']([^""'#>]+)[""'][^>]*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex HtmlStylesheetHrefRegex = new(
            @"<link\b[^>]*\bhref\s*=\s*[""']([^""'#>]+)[""'][^>]*>",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex ExplicitFilenameHintRegex = new(
            @"(?:^|[\s(`'""*\[/\\])([A-Za-z0-9_.\-]+(?:/[A-Za-z0-9_.\-]+)*\.(?:html|htm|css|scss|less|js|mjs|ts|svg|json))(?:$|[\s)`'""*\]:,])",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public static string DefaultSnippetsDirectory => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "minK",
            "ChatSnippets");

        public static string GetManifestPath(string snippetsDirectory)
            => Path.Combine(snippetsDirectory, ManifestFileName);

        public static ChatSnippetManifestRoot LoadManifest(string snippetsDirectory)
        {
            string path = GetManifestPath(snippetsDirectory);
            if (!File.Exists(path))
            {
                return new ChatSnippetManifestRoot();
            }

            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var loaded = JsonSerializer.Deserialize<ChatSnippetManifestRoot>(fs);
                if (loaded != null)
                {
                    loaded.Files = new Dictionary<string, ChatSnippetRecord>(
                        loaded.Files ?? new Dictionary<string, ChatSnippetRecord>(),
                        StringComparer.OrdinalIgnoreCase);
                    loaded.Groups = new Dictionary<string, ChatSnippetGroupRecord>(
                        loaded.Groups ?? new Dictionary<string, ChatSnippetGroupRecord>(),
                        StringComparer.OrdinalIgnoreCase);
                    return loaded;
                }
            }
            catch
            {
            }

            return new ChatSnippetManifestRoot();
        }

        public static void SaveManifest(string snippetsDirectory, ChatSnippetManifestRoot manifest)
        {
            Directory.CreateDirectory(snippetsDirectory);
            string path = GetManifestPath(snippetsDirectory);
            string tmp = path + ".tmp";
            string json = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(tmp, json, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }

        /// <summary>
        /// Stages all sibling code blocks from a minK Chat message to deterministic files in ChatSnippets,
        /// infers logical href/src relationships from HTML tags and Markdown headings/comments, updates
        /// snippets-manifest.json, and returns the full path of the block the user clicked.
        /// </summary>
        public static string StageMessageSnippets(
            string sessionId,
            string messageKey,
            int clickedBlockIndex,
            IReadOnlyList<RawChatCodeBlock> blocks,
            string? overrideSnippetsDirectory = null)
        {
            string dir = overrideSnippetsDirectory ?? DefaultSnippetsDirectory;
            Directory.CreateDirectory(dir);

            if (blocks == null || blocks.Count == 0)
            {
                throw new ArgumentException("At least one code block is required.", nameof(blocks));
            }

            string safeSession = string.IsNullOrWhiteSpace(sessionId) ? "default" : sessionId.Trim();
            string safeMessageKey = string.IsNullOrWhiteSpace(messageKey) ? $"{safeSession}-{DateTime.UtcNow:yyyyMMddHHmmss}" : messageKey.Trim();
            string groupSlug = ComputeShortHexHash(safeMessageKey);
            string groupId = $"grp-{groupSlug}";

            var manifest = LoadManifest(dir);
            var now = DateTimeOffset.UtcNow;

            var stagedRecords = new List<(RawChatCodeBlock Block, ChatSnippetRecord Record, string FullPath)>();
            foreach (var b in blocks)
            {
                string normLang = NormalizeLanguageId(b.Language);
                string ext = MapExtensionForLanguage(normLang);
                string fileName = $"snippet-{groupSlug}-{b.Index + 1}{ext}";
                string fullPath = Path.Combine(dir, fileName);

                File.WriteAllText(fullPath, b.Code ?? "", new UTF8Encoding(false));

                var aliases = new List<string>();
                string? explicitHint = TryInferExplicitFilenameHint(b.PrecedingContext, b.Code, normLang);
                if (!string.IsNullOrEmpty(explicitHint))
                {
                    AddAliasVariants(aliases, explicitHint);
                }

                var rec = new ChatSnippetRecord
                {
                    FileName = fileName,
                    Language = normLang,
                    SessionId = safeSession,
                    GroupId = groupId,
                    BlockIndex = b.Index,
                    VirtualAliases = aliases,
                    UpdatedAtUtc = now
                };
                stagedRecords.Add((b, rec, fullPath));
            }

            // Find primary HTML snippet in this turn (or fall back to the most recent HTML snippet in the same chat session!)
            var htmlTurnItems = stagedRecords.Where(s => s.Record.Language == "html").ToList();
            string? primaryHtmlFileName = htmlTurnItems.FirstOrDefault().Record?.FileName;
            string? referenceHtmlCode = htmlTurnItems.FirstOrDefault().Block?.Code;

            if (string.IsNullOrEmpty(primaryHtmlFileName))
            {
                var prevSessionHtml = manifest.Files.Values
                    .Where(f => string.Equals(f.SessionId, safeSession, StringComparison.OrdinalIgnoreCase) &&
                                f.Language == "html" &&
                                File.Exists(Path.Combine(dir, f.FileName)))
                    .OrderByDescending(f => f.UpdatedAtUtc)
                    .FirstOrDefault();

                if (prevSessionHtml != null)
                {
                    primaryHtmlFileName = prevSessionHtml.FileName;
                    try
                    {
                        referenceHtmlCode = File.ReadAllText(Path.Combine(dir, prevSessionHtml.FileName), Encoding.UTF8);
                    }
                    catch { }
                }
            }

            // Cross-link HTML <script src="..."> and <link href="..."> references to JS/CSS sibling blocks
            if (!string.IsNullOrEmpty(referenceHtmlCode))
            {
                var localScriptRefs = ExtractLocalAssetRefs(referenceHtmlCode, HtmlScriptSrcRegex, isStylesheetTag: false);
                var localCssRefs = ExtractLocalAssetRefs(referenceHtmlCode, HtmlStylesheetHrefRegex, isStylesheetTag: true);

                AssignHtmlRefsToLanguageBlocks(
                    localScriptRefs,
                    stagedRecords.Where(s => s.Record.Language is "javascript" or "typescript").Select(s => s.Record).ToList());

                AssignHtmlRefsToLanguageBlocks(
                    localCssRefs,
                    stagedRecords.Where(s => s.Record.Language is "css" or "scss" or "less").Select(s => s.Record).ToList());
            }

            var groupRecord = new ChatSnippetGroupRecord
            {
                GroupId = groupId,
                SessionId = safeSession,
                PrimaryHtmlFileName = primaryHtmlFileName,
                MemberFileNames = stagedRecords.Select(s => s.Record.FileName).ToList(),
                UpdatedAtUtc = now
            };

            // If this follow-up turn updated JS/CSS for an earlier HTML snippet in the same session, register it on that earlier group too
            if (!string.IsNullOrEmpty(primaryHtmlFileName) &&
                manifest.Files.TryGetValue(primaryHtmlFileName, out var hostHtmlRec) &&
                !string.Equals(hostHtmlRec.GroupId, groupId, StringComparison.OrdinalIgnoreCase) &&
                manifest.Groups.TryGetValue(hostHtmlRec.GroupId, out var hostGroup))
            {
                foreach (var s in stagedRecords)
                {
                    if (!hostGroup.MemberFileNames.Contains(s.Record.FileName, StringComparer.OrdinalIgnoreCase))
                    {
                        hostGroup.MemberFileNames.Add(s.Record.FileName);
                    }
                }
                hostGroup.UpdatedAtUtc = now;
            }

            foreach (var s in stagedRecords)
            {
                if (s.Record.Language != "html" && !string.IsNullOrEmpty(primaryHtmlFileName))
                {
                    s.Record.LinkedHostHtmlFileName = primaryHtmlFileName;
                }
                manifest.Files[s.Record.FileName] = s.Record;
            }

            manifest.Groups[groupId] = groupRecord;
            SaveManifest(dir, manifest);

            var clicked = stagedRecords.FirstOrDefault(s => s.Block.Index == clickedBlockIndex);
            return !string.IsNullOrEmpty(clicked.FullPath) ? clicked.FullPath : stagedRecords[0].FullPath;
        }

        /// <summary>
        /// Given the path of an HTML file on disk, checks if a snippets-manifest.json exists alongside it
        /// and returns all linked CSS/JS companion snippets (ordered latest-last so follow-up overrides win).
        /// </summary>
        public static List<ResolvedCompanionSnippet> GetLinkedCompanionsForHtml(string? htmlFilePath)
        {
            var results = new List<ResolvedCompanionSnippet>();
            if (string.IsNullOrWhiteSpace(htmlFilePath)) return results;

            string? dir = Path.GetDirectoryName(htmlFilePath);
            string fileName = Path.GetFileName(htmlFilePath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName)) return results;
            if (!File.Exists(GetManifestPath(dir))) return results;

            var manifest = LoadManifest(dir);
            if (!manifest.Files.TryGetValue(fileName, out var htmlRec)) return results;

            var candidateNames = new List<string>();
            if (manifest.Groups.TryGetValue(htmlRec.GroupId, out var grp))
            {
                candidateNames.AddRange(grp.MemberFileNames);
            }

            // Also include any snippets in the same session explicitly pointing to this HTML host
            foreach (var f in manifest.Files.Values.OrderBy(x => x.UpdatedAtUtc))
            {
                if (string.Equals(f.LinkedHostHtmlFileName, fileName, StringComparison.OrdinalIgnoreCase) &&
                    !candidateNames.Contains(f.FileName, StringComparer.OrdinalIgnoreCase))
                {
                    candidateNames.Add(f.FileName);
                }
            }

            foreach (string memberName in candidateNames)
            {
                if (string.Equals(memberName, fileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!manifest.Files.TryGetValue(memberName, out var compRec)) continue;
                if (compRec.Language is not ("javascript" or "typescript" or "css" or "scss" or "less")) continue;

                string compFullPath = Path.Combine(dir, compRec.FileName);
                var aliases = new List<string>(compRec.VirtualAliases);
                AddAliasVariants(aliases, compRec.FileName);

                string previewLang = compRec.Language is "javascript" or "typescript" ? "javascript" : "css";
                results.Add(new ResolvedCompanionSnippet(compFullPath, compRec.FileName, previewLang, aliases));
            }

            return results;
        }

        /// <summary>
        /// Given the path of a non-HTML companion snippet (e.g. a .js or .css chat snippet),
        /// returns the full path of its linked HTML host snippet if defined in snippets-manifest.json.
        /// </summary>
        public static string? TryGetLinkedHostHtmlPath(string? companionFilePath)
        {
            if (string.IsNullOrWhiteSpace(companionFilePath)) return null;
            string? dir = Path.GetDirectoryName(companionFilePath);
            string fileName = Path.GetFileName(companionFilePath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName)) return null;
            if (!File.Exists(GetManifestPath(dir))) return null;

            var manifest = LoadManifest(dir);
            if (!manifest.Files.TryGetValue(fileName, out var rec)) return null;

            string? hostName = rec.LinkedHostHtmlFileName;
            if (string.IsNullOrEmpty(hostName) && manifest.Groups.TryGetValue(rec.GroupId, out var grp))
            {
                hostName = grp.PrimaryHtmlFileName;
            }

            if (!string.IsNullOrEmpty(hostName))
            {
                string full = Path.Combine(dir, hostName);
                if (File.Exists(full)) return full;
            }
            return null;
        }

        /// <summary>
        /// Returns any virtual aliases (e.g. "script.js", "styles/main.css") registered for a snippet file path.
        /// </summary>
        public static List<string> GetVirtualAliasesForFile(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return new List<string>();
            string? dir = Path.GetDirectoryName(filePath);
            string fileName = Path.GetFileName(filePath);
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(fileName)) return new List<string>();
            if (!File.Exists(GetManifestPath(dir))) return new List<string>();

            var manifest = LoadManifest(dir);
            return manifest.Files.TryGetValue(fileName, out var rec)
                ? new List<string>(rec.VirtualAliases)
                : new List<string>();
        }

        private static void AssignHtmlRefsToLanguageBlocks(
            List<string> htmlAssetRefs,
            List<ChatSnippetRecord> langBlocks)
        {
            if (htmlAssetRefs.Count == 0 || langBlocks.Count == 0) return;

            var unmatchedRefs = new List<string>();
            var matchedBlocks = new HashSet<ChatSnippetRecord>();

            // First pass: check if any block already has a matching explicit filename hint
            foreach (string href in htmlAssetRefs)
            {
                string baseHref = Path.GetFileName(href.Replace('\\', '/'));
                var exactBlock = langBlocks.FirstOrDefault(b =>
                    b.VirtualAliases.Any(a =>
                        string.Equals(a, href, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(Path.GetFileName(a), baseHref, StringComparison.OrdinalIgnoreCase)));

                if (exactBlock != null)
                {
                    AddAliasVariants(exactBlock.VirtualAliases, href);
                    matchedBlocks.Add(exactBlock);
                }
                else
                {
                    unmatchedRefs.Add(href);
                }
            }

            // Second pass: pair remaining local HTML refs in document order with remaining blocks of that language
            var remainingBlocks = langBlocks.Where(b => !matchedBlocks.Contains(b)).ToList();
            int pairCount = Math.Min(unmatchedRefs.Count, remainingBlocks.Count);
            for (int i = 0; i < pairCount; i++)
            {
                AddAliasVariants(remainingBlocks[i].VirtualAliases, unmatchedRefs[i]);
            }

            // Fallback: if there is only 1 block of this language and multiple or 1 ref, ensure remaining refs map cleanly if unclaimed
            if (langBlocks.Count == 1 && unmatchedRefs.Count > pairCount)
            {
                foreach (string extraRef in unmatchedRefs.Skip(pairCount))
                {
                    AddAliasVariants(langBlocks[0].VirtualAliases, extraRef);
                }
            }
        }

        private static List<string> ExtractLocalAssetRefs(string html, Regex tagRx, bool isStylesheetTag)
        {
            var refs = new List<string>();
            foreach (Match m in tagRx.Matches(html))
            {
                string wholeTag = m.Value;
                if (isStylesheetTag)
                {
                    // Ignore <link rel="icon"> or <link rel="preconnect"> unless rel="stylesheet" or .css href
                    bool hasStylesheetRel = Regex.IsMatch(wholeTag, @"\brel\s*=\s*[""'][^""']*stylesheet[^""']*[""']", RegexOptions.IgnoreCase);
                    string rawCand = m.Groups[1].Value.Trim();
                    if (!hasStylesheetRel && !rawCand.EndsWith(".css", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                }

                string target = m.Groups[1].Value.Trim();
                int qIdx = target.IndexOfAny(new[] { '?', '#' });
                if (qIdx > 0) target = target[..qIdx];

                if (string.IsNullOrWhiteSpace(target) ||
                    target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("//", StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!refs.Contains(target, StringComparer.OrdinalIgnoreCase))
                {
                    refs.Add(target);
                }
            }
            return refs;
        }

        private static string? TryInferExplicitFilenameHint(string? precedingMarkdown, string? code, string normLang)
        {
            // Check last ~2 lines of preceding Markdown heading/label first (e.g. "### JavaScript (script.js)")
            if (!string.IsNullOrWhiteSpace(precedingMarkdown))
            {
                string tail = precedingMarkdown.Length > 200 ? precedingMarkdown[^200..] : precedingMarkdown;
                var matches = ExplicitFilenameHintRegex.Matches(tail);
                for (int i = matches.Count - 1; i >= 0; i--)
                {
                    string candidate = matches[i].Groups[1].Value.Trim();
                    if (DoesExtensionMatchLanguage(candidate, normLang))
                    {
                        return candidate;
                    }
                }
            }

            // Check first 2 lines of the code block itself for comment filename hints (e.g. "// script.js" or "/* style.css */")
            if (!string.IsNullOrWhiteSpace(code))
            {
                string firstLines = string.Join("\n", code.Split('\n').Take(2));
                if (firstLines.TrimStart().StartsWith("//", StringComparison.Ordinal) ||
                    firstLines.TrimStart().StartsWith("/*", StringComparison.Ordinal) ||
                    firstLines.TrimStart().StartsWith("<!--", StringComparison.Ordinal))
                {
                    var m = ExplicitFilenameHintRegex.Match(firstLines);
                    if (m.Success && DoesExtensionMatchLanguage(m.Groups[1].Value, normLang))
                    {
                        return m.Groups[1].Value.Trim();
                    }
                }
            }

            return null;
        }

        private static bool DoesExtensionMatchLanguage(string fileName, string normLang)
        {
            string ext = Path.GetExtension(fileName).ToLowerInvariant();
            return normLang switch
            {
                "html" => ext is ".html" or ".htm",
                "javascript" or "typescript" => ext is ".js" or ".mjs" or ".ts",
                "css" or "scss" or "less" => ext is ".css" or ".scss" or ".less",
                "json" => ext == ".json",
                "xml" => ext is ".svg" or ".xml",
                _ => false
            };
        }

        private static void AddAliasVariants(List<string> list, string rawAlias)
        {
            if (string.IsNullOrWhiteSpace(rawAlias)) return;
            string clean = rawAlias.Trim().Replace('\\', '/');
            string trimmedRel = clean.TrimStart('.', '/');
            string baseName = Path.GetFileName(clean);

            foreach (string v in new[] { clean, trimmedRel, baseName })
            {
                if (!string.IsNullOrWhiteSpace(v) && !list.Contains(v, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(v);
                }
            }
        }

        public static string NormalizeLanguageId(string? rawLang)
        {
            return (rawLang ?? "").Trim().ToLowerInvariant() switch
            {
                "html" or "htm" or "xhtml" => "html",
                "css" => "css",
                "scss" => "scss",
                "less" => "less",
                "js" or "javascript" or "jsx" or "mjs" => "javascript",
                "ts" or "typescript" or "tsx" => "typescript",
                "py" or "python" => "python",
                "rs" or "rust" => "rust",
                "cs" or "csharp" or "c#" => "csharp",
                "cpp" or "c++" or "c" => "cpp",
                "go" or "golang" => "go",
                "lua" => "lua",
                "json" or "jsonc" => "json",
                "md" or "markdown" => "markdown",
                "svg" => "svg",
                "xml" => "xml",
                "yaml" or "yml" => "yaml",
                "sql" => "sql",
                "sh" or "bash" or "shell" => "shell",
                "ps1" or "powershell" => "powershell",
                _ => "plaintext"
            };
        }

        public static string MapExtensionForLanguage(string normLang)
        {
            return normLang switch
            {
                "html" => ".html",
                "css" => ".css",
                "scss" => ".scss",
                "less" => ".less",
                "javascript" => ".js",
                "typescript" => ".ts",
                "python" => ".py",
                "rust" => ".rs",
                "csharp" => ".cs",
                "cpp" => ".cpp",
                "go" => ".go",
                "lua" => ".lua",
                "json" => ".json",
                "markdown" => ".md",
                "svg" => ".svg",
                "xml" => ".xml",
                "yaml" => ".yaml",
                "sql" => ".sql",
                "shell" => ".sh",
                "powershell" => ".ps1",
                _ => ".txt"
            };
        }

        private static string ComputeShortHexHash(string input)
        {
            byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
            return Convert.ToHexString(bytes)[..10].ToLowerInvariant();
        }
    }
}

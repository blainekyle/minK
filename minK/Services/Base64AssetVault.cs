using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace mink.Services
{
    public enum DuplicateBase64ResolutionMode
    {
        DeduplicateInFile,
        ExtractToExternalFile,
        InlineFullCopies
    }

    public sealed class Base64AssetEntry
    {
        public int Index { get; init; }
        public string Hash8 { get; init; } = "";
        public string PayloadPrefix4 { get; init; } = "";
        public string MimeType { get; init; } = "application/octet-stream";
        public string Extension { get; init; } = ".bin";
        public string StubUrl { get; init; } = "";
        public string OriginalLiteral { get; init; } = "";
        public byte[] DecodedBytes { get; init; } = Array.Empty<byte>();
        public int DecodedByteLength => DecodedBytes.Length;
        public int InitialOccurrenceCount { get; set; }
        public (int Width, int Height)? IntrinsicDimensions { get; init; }

        public string SuggestedFileName => $"asset-{Index}-{Hash8}{Extension}";

        public string FormattedSize => DecodedByteLength >= 1024 * 1024
            ? $"{DecodedByteLength / (1024.0 * 1024.0):F2} MB"
            : $"{Math.Max(0.1, DecodedByteLength / 1024.0):F1} KB";
    }

    public sealed record DuplicatedBase64AssetNotice(
        Base64AssetEntry Entry,
        int BeforeCount,
        int AfterCount,
        long AddedRawChars)
    {
        public int ExtraCopies => Math.Max(0, AfterCount - Math.Max(1, BeforeCount));
    }

    /// <summary>
    /// Thread-safe bounded in-memory registry serving decoded Base64 binary assets over https://mink.b64/*
    /// to docked and detached WebView2 preview surfaces. Eliminates multi-megabyte NavigateToString payloads
    /// and bypasses WebView2's 2 MB NavigateToString string limit while keeping editor buffers 100% pure Base64.
    /// </summary>
    public static class Base64PreviewAssetRegistry
    {
        private const int MaxCachedEntries = 256;
        private static readonly ConcurrentDictionary<string, (string MimeType, byte[] Bytes)> Assets =
            new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentQueue<string> InsertionOrder = new();

        public static string Register(string hash12, string prefix4, string extension, string mimeType, byte[] bytes)
        {
            string safePrefix = Regex.Replace(prefix4 ?? "", @"[^A-Za-z0-9]", "x");
            string ext = string.IsNullOrWhiteSpace(extension) ? ".bin" : (extension.StartsWith('.') ? extension : "." + extension);
            string key = $"p-{hash12}-{safePrefix}{ext}".ToLowerInvariant();

            if (Assets.TryAdd(key, (mimeType, bytes)))
            {
                InsertionOrder.Enqueue(key);
                while (Assets.Count > MaxCachedEntries && InsertionOrder.TryDequeue(out string? oldest))
                {
                    Assets.TryRemove(oldest, out _);
                }
            }
            else
            {
                Assets[key] = (mimeType, bytes);
            }

            return $"https://mink.b64/{key}";
        }

        public static bool TryResolve(string? requestUri, out (string MimeType, byte[] Bytes) asset)
        {
            asset = default;
            if (string.IsNullOrWhiteSpace(requestUri)) return false;

            if (!Uri.TryCreate(requestUri, UriKind.Absolute, out var uri)) return false;
            if (!string.Equals(uri.Host, "mink.b64", StringComparison.OrdinalIgnoreCase)) return false;

            string key = uri.AbsolutePath.TrimStart('/');
            if (string.IsNullOrEmpty(key)) return false;

            return Assets.TryGetValue(key, out asset);
        }
    }

    /// <summary>
    /// Ephemeral content-addressed Base64 virtualization layer for LLM prompt minification,
    /// zero-leak restoration before Monaco diffing, post-turn duplicate Base64 bloat detection,
    /// single-file native deduplication, and in-memory WebView2 preview asset serving.
    /// </summary>
    public sealed class Base64AssetVault
    {
        public const string VirtualHostOrigin = "https://mink.b64";
        public const string FallbackHallucinatedPlaceholderSvg =
            "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='64' height='64' viewBox='0 0 64 64'%3E%3Crect width='64' height='64' rx='8' fill='%23262b36'/%3E%3Cpath d='M16 44l10-12 8 9 6-7 8 10H16z' fill='%2364748b'/%3E%3Ccircle cx='24' cy='22' r='4' fill='%2394a3b8'/%3E%3C/svg%3E";

        private static readonly Regex DataUriBase64Regex = new(
            @"data:(?<mime>[a-zA-Z0-9.+\-\/]+)?(?:\s*;\s*(?!base64\b)[a-zA-Z0-9\-=+.]+)*\s*;\s*base64,(?<payload>[A-Za-z0-9+\/=_\-\r\n\t ]{24,})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Matches valid or slightly model-mangled mink.b64 asset references (with or without https://, with or without hash)
        private static readonly Regex StubReferenceRegex = new(
            @"(?:https?://)?mink\.b64/asset-(?<idx>\d+)(?:-(?<hash>[0-9a-fA-F]{4,16}))?(?:\.[a-zA-Z0-9]+)?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Strips echoed system-prompt metadata accidentally pasted after a stub URL inside quotes/parens
        private static readonly Regex EchoedInlineAnnotationRegex = new(
            @"((?:https?://)?mink\.b64/asset-\d+(?:-[0-9a-fA-F]{4,16})?(?:\.[a-zA-Z0-9]+)?)\s*(?:—|--|\(mime:)\s*[^""'<>)\r\n]*inline Base64[^""'<>)\r\n]*",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Strips standalone echoed system-prompt legend lines / HTML comments
        private static readonly Regex EchoedStandaloneLegendLineRegex = new(
            @"(?im)^[ \t]*(?:<!--\s*)?(?:-\s*)?`?(?:https?://)?mink\.b64/asset-\d+[^`\r\n]*`?\s*(?:—|--|\(mime:)[^\r\n]*inline Base64[^\r\n]*(?:-->)?[ \t]*\r?\n?",
            RegexOptions.Compiled);

        // Catches any remaining hallucinated mink.b64 URL that wasn't in the vault
        private static readonly Regex AnyResidualMinkB64UriRegex = new(
            @"(?:https?://)?mink\.b64/[^\s""'<>)\]]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly string _originalText;
        private readonly bool _originalContainedLiteralMinkB64;
        private readonly List<Base64AssetEntry> _entries = new();
        private readonly Dictionary<string, Base64AssetEntry> _byHash8 = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<int, Base64AssetEntry> _byIndex = new();

        public string StubbedText { get; private set; } = "";
        public IReadOnlyList<Base64AssetEntry> Entries => _entries;
        public bool HasAssets => _entries.Count > 0;

        private Base64AssetVault(string originalText)
        {
            _originalText = originalText ?? "";
            _originalContainedLiteralMinkB64 = _originalText.IndexOf("mink.b64", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static Base64AssetVault VirtualizeDocument(string? rawDocumentText)
        {
            string source = rawDocumentText ?? "";
            var vault = new Base64AssetVault(source);

            if (string.IsNullOrEmpty(source) || source.IndexOf("base64,", StringComparison.OrdinalIgnoreCase) < 0)
            {
                vault.StubbedText = source;
                return vault;
            }

            vault.StubbedText = DataUriBase64Regex.Replace(source, match =>
            {
                string fullLiteral = match.Value;
                string rawMime = match.Groups["mime"].Value.Trim();
                string mime = string.IsNullOrEmpty(rawMime) ? "application/octet-stream" : rawMime.ToLowerInvariant();
                string rawPayload = match.Groups["payload"].Value;

                // Trim trailing whitespace that belongs to multiline formatting AFTER the base64 literal
                string trimmedEndPayload = rawPayload.TrimEnd(' ', '\t', '\r', '\n');
                string trailingWhitespace = rawPayload[trimmedEndPayload.Length..];
                if (trimmedEndPayload.Length < 24)
                {
                    return fullLiteral;
                }

                string exactDataLiteral = fullLiteral[..(fullLiteral.Length - trailingWhitespace.Length)];
                string compactBase64 = CompactBase64(trimmedEndPayload);
                if (compactBase64.Length < 24 || !TryDecodeBase64Lenient(compactBase64, out byte[] decoded) || decoded.Length == 0)
                {
                    return fullLiteral;
                }

                string hash8 = ComputeSha256Hex(compactBase64, 8);
                if (!vault._byHash8.TryGetValue(hash8, out var entry))
                {
                    int nextIdx = vault._entries.Count + 1;
                    string ext = InferExtensionFromMime(mime, decoded);
                    string prefix4 = compactBase64.Length >= 4 ? compactBase64[..4] : compactBase64;
                    string stubUrl = $"{VirtualHostOrigin}/asset-{nextIdx}-{hash8}{ext}";

                    entry = new Base64AssetEntry
                    {
                        Index = nextIdx,
                        Hash8 = hash8,
                        PayloadPrefix4 = prefix4,
                        MimeType = mime,
                        Extension = ext,
                        StubUrl = stubUrl,
                        OriginalLiteral = exactDataLiteral,
                        DecodedBytes = decoded,
                        InitialOccurrenceCount = 1,
                        IntrinsicDimensions = TryReadImageDimensions(mime, decoded)
                    };

                    vault._entries.Add(entry);
                    vault._byHash8[hash8] = entry;
                    vault._byIndex[nextIdx] = entry;
                }
                else
                {
                    entry.InitialOccurrenceCount++;
                }

                return entry.StubUrl + trailingWhitespace;
            });

            return vault;
        }

        private static readonly Regex PreviewAttributeOrCssDataUriRegex = new(
            @"(?<prefix>(?:\b(?:src|href|poster|xlink:href)\s*=\s*[""']\s*|\burl\(\s*[""']?\s*))(?<uri>data:(?<mime>[a-zA-Z0-9.+\-\/]+)?(?:\s*;\s*(?!base64\b)[a-zA-Z0-9\-=+.]+)*\s*;\s*base64,(?<payload>[A-Za-z0-9+\/=_\-\r\n\t ]{24,}))",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Rewrites inline data:...;base64,... literals inside HTML attributes and CSS url(...) into
        /// https://mink.b64/p-... URLs backed by Base64PreviewAssetRegistry so WebView2 serves binary
        /// bytes directly from RAM without altering literal code examples inside &lt;pre&gt;&lt;code&gt;.
        /// </summary>
        public static string VirtualizeForPreviewHtml(string? html)
        {
            if (string.IsNullOrEmpty(html) || html.IndexOf("base64,", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return html ?? "";
            }

            return PreviewAttributeOrCssDataUriRegex.Replace(html, match =>
            {
                string prefix = match.Groups["prefix"].Value;
                string rawMime = match.Groups["mime"].Value.Trim();
                string mime = string.IsNullOrEmpty(rawMime) ? "application/octet-stream" : rawMime.ToLowerInvariant();
                string rawPayload = match.Groups["payload"].Value;

                string trimmedEndPayload = rawPayload.TrimEnd(' ', '\t', '\r', '\n');
                string trailingWhitespace = rawPayload[trimmedEndPayload.Length..];
                if (trimmedEndPayload.Length < 24)
                {
                    return match.Value;
                }

                string compactBase64 = CompactBase64(trimmedEndPayload);
                if (compactBase64.Length < 24 || !TryDecodeBase64Lenient(compactBase64, out byte[] decoded) || decoded.Length == 0)
                {
                    return match.Value;
                }

                string hash12 = ComputeSha256Hex(compactBase64, 12);
                string prefix4 = compactBase64.Length >= 4 ? compactBase64[..4] : compactBase64;
                string ext = InferExtensionFromMime(mime, decoded);
                string url = Base64PreviewAssetRegistry.Register(hash12, prefix4, ext, mime, decoded);
                return prefix + url + trailingWhitespace;
            });
        }

        public string BuildSystemPromptLegend()
        {
            if (!HasAssets) return "";

            var sb = new StringBuilder();
            sb.AppendLine();
            sb.AppendLine("EMBEDDED BINARY ASSETS (virtualized internally by minK):");
            foreach (var entry in _entries)
            {
                string dimPart = entry.IntrinsicDimensions.HasValue
                    ? $", {entry.IntrinsicDimensions.Value.Width}x{entry.IntrinsicDimensions.Value.Height}px"
                    : "";
                sb.AppendLine($"- `{entry.StubUrl}` (mime: {entry.MimeType}, size: {entry.FormattedSize}{dimPart}, inline Base64 — keep this exact URL when preserving/moving the asset; avoid unnecessary duplication)");
            }
            sb.Append("Do NOT output the parenthetical asset descriptions inside code; use only the exact `https://mink.b64/...` URL where an existing asset belongs.");
            return sb.ToString();
        }

        /// <summary>
        /// Strips any accidentally echoed prompt metadata lines/suffixes before counting duplicates or restoring.
        /// </summary>
        public string SanitizeStubbedOutput(string? proposedStubbedText)
        {
            if (string.IsNullOrEmpty(proposedStubbedText)) return "";

            string cleaned = proposedStubbedText;
            if (!_originalContainedLiteralMinkB64)
            {
                cleaned = EchoedStandaloneLegendLineRegex.Replace(cleaned, "");
                cleaned = EchoedInlineAnnotationRegex.Replace(cleaned, "$1");
            }
            return cleaned;
        }

        /// <summary>
        /// Detects any virtualized Base64 asset whose occurrence count increased in the proposed edit
        /// above <paramref name="minAddedRawChars"/> (default 2,048 chars so tiny 1x1 pixels don't nag).
        /// </summary>
        public List<DuplicatedBase64AssetNotice> DetectDuplicatedAssets(
            string? proposedStubbedText,
            int minAddedRawChars = 2048)
        {
            var notices = new List<DuplicatedBase64AssetNotice>();
            if (!HasAssets || string.IsNullOrEmpty(proposedStubbedText)) return notices;

            string sanitized = SanitizeStubbedOutput(proposedStubbedText);
            var counts = CountAssetReferences(sanitized);

            foreach (var entry in _entries)
            {
                counts.TryGetValue(entry.Index, out int afterCount);
                if (afterCount > entry.InitialOccurrenceCount && afterCount >= 2)
                {
                    int extraCopies = afterCount - Math.Max(1, entry.InitialOccurrenceCount);
                    long addedChars = (long)extraCopies * entry.OriginalLiteral.Length;
                    if (addedChars >= minAddedRawChars)
                    {
                        notices.Add(new DuplicatedBase64AssetNotice(
                            entry,
                            entry.InitialOccurrenceCount,
                            afterCount,
                            addedChars));
                    }
                }
            }

            return notices;
        }

        /// <summary>
        /// Restores stub URLs back to real document syntax according to the selected resolution strategy,
        /// followed by the Zero-Leak Firewall guaranteeing no internal mink.b64 URL ever enters Monaco.
        /// </summary>
        public string RestoreToRealDocument(
            string? proposedStubbedText,
            string documentLanguage = "html",
            DuplicateBase64ResolutionMode duplicateMode = DuplicateBase64ResolutionMode.InlineFullCopies,
            IReadOnlyDictionary<int, string>? externalRelativeLinksByAssetIndex = null,
            ISet<int>? duplicatedAssetIndicesToDeduplicate = null)
        {
            if (string.IsNullOrEmpty(proposedStubbedText)) return "";

            string working = SanitizeStubbedOutput(proposedStubbedText);

            if (HasAssets)
            {
                // 1. Apply external file link rewrites first if the user chose "Extract to External File & Link"
                if (duplicateMode == DuplicateBase64ResolutionMode.ExtractToExternalFile &&
                    externalRelativeLinksByAssetIndex != null &&
                    externalRelativeLinksByAssetIndex.Count > 0)
                {
                    working = StubReferenceRegex.Replace(working, m =>
                    {
                        var entry = ResolveStubMatch(m);
                        if (entry != null && externalRelativeLinksByAssetIndex.TryGetValue(entry.Index, out string? relPath) &&
                            !string.IsNullOrWhiteSpace(relPath))
                        {
                            return relPath;
                        }
                        return m.Value;
                    });
                }

                // 2. Apply single-file native deduplication for duplicated assets if selected
                if (duplicateMode == DuplicateBase64ResolutionMode.DeduplicateInFile)
                {
                    var counts = CountAssetReferences(working);
                    var dedupTargets = _entries
                        .Where(e => counts.TryGetValue(e.Index, out int c) && c >= 2 &&
                                    (duplicatedAssetIndicesToDeduplicate == null || duplicatedAssetIndicesToDeduplicate.Contains(e.Index)))
                        .ToList();

                    if (dedupTargets.Count > 0)
                    {
                        working = ApplySingleFileDeduplication(working, documentLanguage, dedupTargets);
                    }
                }

                // 3. Expand all remaining stub URLs (single-use or InlineFullCopies) back to exact original data:...;base64,...
                working = StubReferenceRegex.Replace(working, m =>
                {
                    var entry = ResolveStubMatch(m);
                    return entry != null ? entry.OriginalLiteral : m.Value;
                });
            }

            // 4. Hard Zero-Leak Firewall: ensure zero residual/hallucinated mink.b64 strings ever reach Monaco
            if (!_originalContainedLiteralMinkB64 &&
                working.IndexOf("mink.b64", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                working = AnyResidualMinkB64UriRegex.Replace(working, FallbackHallucinatedPlaceholderSvg);
            }

            return working;
        }

        public string PrettifyAssistantExplanation(string? explanation)
        {
            if (string.IsNullOrEmpty(explanation)) return "";

            string pretty = StubReferenceRegex.Replace(explanation, m =>
            {
                var entry = ResolveStubMatch(m);
                return entry != null
                    ? $"[Embedded Asset #{entry.Index} — {entry.MimeType}]"
                    : "[Embedded Asset]";
            });

            if (!_originalContainedLiteralMinkB64 &&
                pretty.IndexOf("mink.b64", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                pretty = AnyResidualMinkB64UriRegex.Replace(pretty, "[Embedded Asset]");
            }

            return pretty;
        }

        private Dictionary<int, int> CountAssetReferences(string text)
        {
            var counts = new Dictionary<int, int>();
            foreach (Match m in StubReferenceRegex.Matches(text))
            {
                var entry = ResolveStubMatch(m);
                if (entry != null)
                {
                    counts.TryGetValue(entry.Index, out int cur);
                    counts[entry.Index] = cur + 1;
                }
            }
            return counts;
        }

        private Base64AssetEntry? ResolveStubMatch(Match m)
        {
            string hashGroup = m.Groups["hash"].Value;
            if (!string.IsNullOrEmpty(hashGroup))
            {
                if (_byHash8.TryGetValue(hashGroup, out var exactByHash))
                {
                    return exactByHash;
                }
                var prefixMatch = _entries.FirstOrDefault(e =>
                    e.Hash8.StartsWith(hashGroup, StringComparison.OrdinalIgnoreCase) ||
                    hashGroup.StartsWith(e.Hash8, StringComparison.OrdinalIgnoreCase));
                if (prefixMatch != null)
                {
                    return prefixMatch;
                }
            }

            if (int.TryParse(m.Groups["idx"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) &&
                _byIndex.TryGetValue(idx, out var byIdx))
            {
                return byIdx;
            }

            return null;
        }

        private string ApplySingleFileDeduplication(
            string text,
            string documentLanguage,
            List<Base64AssetEntry> targets)
        {
            string lang = (documentLanguage ?? "html").Trim().ToLowerInvariant();
            var targetSet = new Dictionary<int, Base64AssetEntry>(targets.ToDictionary(t => t.Index));

            // Strategy A: Markdown (.md) -> CommonMark reference-style definitions at EOF: ![alt][mink-asset-1]
            if (lang == "markdown")
            {
                var usedDefs = new List<Base64AssetEntry>();
                var mdImgRegex = new Regex(@"!\[(?<alt>[^\]]*)\]\(\s*(?<url>(?:https?://)?mink\.b64/asset-\d+[^)\s]*)\s*\)");
                string updatedMd = mdImgRegex.Replace(text, m =>
                {
                    var stubMatch = StubReferenceRegex.Match(m.Groups["url"].Value);
                    var entry = stubMatch.Success ? ResolveStubMatch(stubMatch) : null;
                    if (entry != null && targetSet.ContainsKey(entry.Index))
                    {
                        if (!usedDefs.Contains(entry)) usedDefs.Add(entry);
                        return $"![{m.Groups["alt"].Value}][asset-{entry.Index}-{entry.Hash8}]";
                    }
                    return m.Value;
                });

                if (usedDefs.Count > 0)
                {
                    var sb = new StringBuilder(updatedMd.TrimEnd());
                    sb.AppendLine();
                    sb.AppendLine();
                    foreach (var entry in usedDefs)
                    {
                        string oneLineUri = Regex.Replace(entry.OriginalLiteral, @"\s+", "");
                        sb.AppendLine($"[asset-{entry.Index}-{entry.Hash8}]: <{oneLineUri}>");
                    }
                    return sb.ToString();
                }
            }

            // Strategy B: Pure CSS (.css / .scss / .less) -> :root { --mink-asset-N: url("data:..."); } + var(--mink-asset-N)
            if (lang is "css" or "scss" or "less")
            {
                return ApplyCssVariableDeduplication(text, targets, targetSet);
            }

            // Strategy C: HTML (.html) -> Check if uses are CSS url(...) or HTML src/href attributes (or both!)
            if (lang is "html" or "xml")
            {
                var jsHydratedAssets = new List<Base64AssetEntry>();

                // Rewrite src="https://mink.b64/asset-..." on <img>, <audio>, <video>, <source> to data-mink-asset="asset-N-hash"
                var htmlSrcAttrRegex = new Regex(
                    @"\b(?<attr>src)\s*=\s*(?<q>[""'])(?<url>(?:https?://)?mink\.b64/asset-\d+[^""']*)\k<q>",
                    RegexOptions.IgnoreCase);

                string updatedHtml = htmlSrcAttrRegex.Replace(text, m =>
                {
                    var stubMatch = StubReferenceRegex.Match(m.Groups["url"].Value);
                    var entry = stubMatch.Success ? ResolveStubMatch(stubMatch) : null;
                    if (entry != null && targetSet.ContainsKey(entry.Index))
                    {
                        if (!jsHydratedAssets.Contains(entry)) jsHydratedAssets.Add(entry);
                        string key = $"asset-{entry.Index}-{entry.Hash8}";
                        return $"data-mink-asset=\"{key}\"";
                    }
                    return m.Value;
                });

                // Also rewrite CSS url("https://mink.b64/asset-...") inside <style> / inline style="" to var(--mink-asset-N-hash)
                var cssVarAssets = new List<Base64AssetEntry>();
                var cssUrlRegex = new Regex(
                    @"url\(\s*[""']?(?<url>(?:https?://)?mink\.b64/asset-\d+[^""')\s]*)[""']?\s*\)",
                    RegexOptions.IgnoreCase);

                updatedHtml = cssUrlRegex.Replace(updatedHtml, m =>
                {
                    var stubMatch = StubReferenceRegex.Match(m.Groups["url"].Value);
                    var entry = stubMatch.Success ? ResolveStubMatch(stubMatch) : null;
                    if (entry != null && targetSet.ContainsKey(entry.Index))
                    {
                        if (!cssVarAssets.Contains(entry)) cssVarAssets.Add(entry);
                        return $"var(--mink-asset-{entry.Index}-{entry.Hash8})";
                    }
                    return m.Value;
                });

                if (cssVarAssets.Count > 0)
                {
                    var cssDecl = new StringBuilder();
                    cssDecl.Append("<style id=\"mink-b64-vars\">\n  :root {\n");
                    foreach (var entry in cssVarAssets)
                    {
                        string oneLine = Regex.Replace(entry.OriginalLiteral, @"\s+", "");
                        cssDecl.Append($"    --mink-asset-{entry.Index}-{entry.Hash8}: url(\"{oneLine}\");\n");
                    }
                    cssDecl.Append("  }\n</style>");

                    int headClose = updatedHtml.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
                    updatedHtml = headClose >= 0
                        ? updatedHtml.Insert(headClose, "  " + cssDecl + "\n")
                        : cssDecl + "\n" + updatedHtml;
                }

                if (jsHydratedAssets.Count > 0)
                {
                    var mapDict = new Dictionary<string, string>();
                    foreach (var entry in jsHydratedAssets)
                    {
                        mapDict[$"asset-{entry.Index}-{entry.Hash8}"] = Regex.Replace(entry.OriginalLiteral, @"\s+", "");
                    }
                    string jsonMap = JsonSerializer.Serialize(
                        mapDict,
                        new JsonSerializerOptions
                        {
                            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
                        });
                    string loaderBlock =
                        $"<script id=\"mink-b64-assets\" type=\"application/json\">{jsonMap}</script>\n" +
                        "<script>(() => { const el = document.getElementById('mink-b64-assets'); if (!el) return; const m = JSON.parse(el.textContent); document.querySelectorAll('[data-mink-asset]').forEach(n => { const v = m[n.getAttribute('data-mink-asset')]; if (v) n.src = v; }); })();</script>";

                    int bodyClose = updatedHtml.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
                    updatedHtml = bodyClose >= 0
                        ? updatedHtml.Insert(bodyClose, "  " + loaderBlock + "\n")
                        : updatedHtml + "\n" + loaderBlock;
                }

                return updatedHtml;
            }

            return text;
        }

        private string ApplyCssVariableDeduplication(
            string cssText,
            List<Base64AssetEntry> targets,
            Dictionary<int, Base64AssetEntry> targetSet)
        {
            var used = new List<Base64AssetEntry>();
            var cssUrlRegex = new Regex(
                @"url\(\s*[""']?(?<url>(?:https?://)?mink\.b64/asset-\d+[^""')\s]*)[""']?\s*\)",
                RegexOptions.IgnoreCase);

            string replaced = cssUrlRegex.Replace(cssText, m =>
            {
                var stubMatch = StubReferenceRegex.Match(m.Groups["url"].Value);
                var entry = stubMatch.Success ? ResolveStubMatch(stubMatch) : null;
                if (entry != null && targetSet.ContainsKey(entry.Index))
                {
                    if (!used.Contains(entry)) used.Add(entry);
                    return $"var(--mink-asset-{entry.Index}-{entry.Hash8})";
                }
                return m.Value;
            });

            if (used.Count == 0) return cssText;

            var rootSb = new StringBuilder();
            rootSb.AppendLine(":root {");
            foreach (var entry in used)
            {
                string oneLine = Regex.Replace(entry.OriginalLiteral, @"\s+", "");
                rootSb.AppendLine($"  --mink-asset-{entry.Index}-{entry.Hash8}: url(\"{oneLine}\");");
            }
            rootSb.AppendLine("}");
            rootSb.AppendLine();
            rootSb.Append(replaced);
            return rootSb.ToString();
        }

        private static string CompactBase64(string raw)
        {
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                if (!char.IsWhiteSpace(c))
                {
                    sb.Append(c == '-' ? '+' : (c == '_' ? '/' : c));
                }
            }
            int mod = sb.Length % 4;
            if (mod == 2) sb.Append("==");
            else if (mod == 3) sb.Append('=');
            return sb.ToString();
        }

        private static bool TryDecodeBase64Lenient(string compact, out byte[] bytes)
        {
            try
            {
                bytes = Convert.FromBase64String(compact);
                return true;
            }
            catch
            {
                bytes = Array.Empty<byte>();
                return false;
            }
        }

        private static string ComputeSha256Hex(string text, int hexChars)
        {
            byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(text));
            return Convert.ToHexString(hash)[..Math.Min(hexChars, hash.Length * 2)].ToLowerInvariant();
        }

        private static string InferExtensionFromMime(string mime, byte[] decoded)
        {
            switch (mime)
            {
                case "image/webp": return ".webp";
                case "image/png": return ".png";
                case "image/jpeg":
                case "image/jpg": return ".jpg";
                case "image/gif": return ".gif";
                case "image/svg+xml": return ".svg";
                case "image/x-icon":
                case "image/vnd.microsoft.icon": return ".ico";
                case "image/avif": return ".avif";
                case "font/woff2":
                case "application/font-woff2": return ".woff2";
                case "font/woff":
                case "application/font-woff": return ".woff";
                case "font/ttf":
                case "application/x-font-ttf": return ".ttf";
                case "font/otf": return ".otf";
                case "audio/mpeg":
                case "audio/mp3": return ".mp3";
                case "audio/wav":
                case "audio/x-wav": return ".wav";
                case "audio/ogg": return ".ogg";
                case "video/mp4": return ".mp4";
                case "video/webm": return ".webm";
                case "application/pdf": return ".pdf";
                case "application/json": return ".json";
            }

            // Magic-byte fallback when data:;base64,... omitted the MIME type
            if (decoded.Length >= 12)
            {
                if (decoded[0] == 0x89 && decoded[1] == 0x50 && decoded[2] == 0x4E && decoded[3] == 0x47) return ".png";
                if (decoded[0] == 0xFF && decoded[1] == 0xD8 && decoded[2] == 0xFF) return ".jpg";
                if (decoded[0] == 0x47 && decoded[1] == 0x49 && decoded[2] == 0x46) return ".gif";
                if (decoded[0] == 0x52 && decoded[1] == 0x49 && decoded[2] == 0x46 && decoded[3] == 0x46 &&
                    decoded[8] == 0x57 && decoded[9] == 0x45 && decoded[10] == 0x42 && decoded[11] == 0x50) return ".webp";
            }

            return ".bin";
        }

        private static (int Width, int Height)? TryReadImageDimensions(string mime, byte[] b)
        {
            try
            {
                // PNG IHDR (big-endian int32 at bytes 16..23)
                if (b.Length >= 24 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47)
                {
                    int w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
                    int h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
                    if (w > 0 && h > 0) return (w, h);
                }
                // GIF logical screen descriptor (little-endian uint16 at bytes 6..9)
                if (b.Length >= 10 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46)
                {
                    int w = b[6] | (b[7] << 8);
                    int h = b[8] | (b[9] << 8);
                    if (w > 0 && h > 0) return (w, h);
                }
                // WebP VP8X / VP8 / VP8L
                if (b.Length >= 30 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
                    b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50)
                {
                    string chunk = Encoding.ASCII.GetString(b, 12, 4);
                    if (chunk == "VP8X")
                    {
                        int w = 1 + (b[24] | (b[25] << 8) | (b[26] << 16));
                        int h = 1 + (b[27] | (b[28] << 8) | (b[29] << 16));
                        if (w > 0 && h > 0) return (w, h);
                    }
                    else if (chunk == "VP8 " && b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A)
                    {
                        int w = (b[26] | (b[27] << 8)) & 0x3FFF;
                        int h = (b[28] | (b[29] << 8)) & 0x3FFF;
                        if (w > 0 && h > 0) return (w, h);
                    }
                    else if (chunk == "VP8L" && b[20] == 0x2F)
                    {
                        uint bits = (uint)(b[21] | (b[22] << 8) | (b[23] << 16) | (b[24] << 24));
                        int w = (int)(bits & 0x3FFF) + 1;
                        int h = (int)((bits >> 14) & 0x3FFF) + 1;
                        if (w > 0 && h > 0) return (w, h);
                    }
                }
            }
            catch
            {
            }
            return null;
        }
    }
}

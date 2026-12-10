using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace mink.Services
{
    public sealed class DocumentChunk
    {
        public string Id { get; init; } = "";
        public string Category { get; init; } = "";
        public string Label { get; init; } = "";
        public int StartIndex { get; init; }
        public int EndIndex { get; init; }
        public int StartLine { get; init; }
        public int EndLine { get; init; }
        public int RawCharCount => Math.Max(0, EndIndex - StartIndex);
        public int EffectiveCharCount { get; init; }
        public string MetadataNote { get; init; } = "";
    }

    public sealed class HtmlCensusSummary
    {
        public bool HasHead { get; init; }
        public int HeadNonStyleItemCount { get; init; }
        public int HeadNonStyleCharCount { get; init; }
        public bool HasStyle { get; init; }
        public int StyleBlockCount { get; init; }
        public int StyleTotalCharCount { get; init; }
        public bool HasBody { get; init; }
        public int BodyTopLevelChildCount { get; init; }
        public int BodyTotalCharCount { get; init; }
        public int StrayOutsideBodyCount { get; init; }
        public int StrayOutsideBodyCharCount { get; init; }
        public int RemainingStructuralEssentialsCharCount { get; init; }
        public int EmbeddedBase64BlobCount { get; init; }
        public int EmbeddedBase64TotalCharCount { get; init; }
    }

    public sealed class DocumentStructureMap
    {
        public string Language { get; init; } = "plaintext";
        public string NormalizedText { get; init; } = "";
        public int TotalChars { get; init; }
        public int EffectiveChars { get; init; }
        public int TotalLines { get; init; }
        public HtmlCensusSummary? HtmlCensus { get; init; }
        public List<DocumentChunk> Chunks { get; init; } = new();
        public string CompactOutlineForOrchestrator { get; init; } = "";

        public DocumentChunk? FindChunk(string? id)
        {
            if (string.IsNullOrWhiteSpace(id)) return null;
            string trimmed = id.Trim();
            return Chunks.FirstOrDefault(c =>
                string.Equals(c.Id, trimmed, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Label, trimmed, StringComparison.OrdinalIgnoreCase));
        }

        public string ExtractSlice(DocumentChunk chunk)
        {
            int start = Math.Clamp(chunk.StartIndex, 0, NormalizedText.Length);
            int end = Math.Clamp(chunk.EndIndex, start, NormalizedText.Length);
            return NormalizedText[start..end];
        }
    }

    /// <summary>
    /// Fast, zero-dependency procedural C# structural analyzer for all minK file types.
    /// Produces an addressable chunk map and compact census for the Scoped Team Orchestrator,
    /// plus deterministic byte/char-range splicing and temporary Base64 token masking so small
    /// worker models never touch out-of-scope sections or large binary data URIs.
    /// </summary>
    public class DocumentStructureService
    {
        private static readonly HashSet<string> VoidHtmlTags = new(StringComparer.OrdinalIgnoreCase)
        {
            "area", "base", "br", "col", "embed", "hr", "img", "input",
            "link", "meta", "param", "source", "track", "wbr"
        };

        private static readonly HashSet<string> AllowedOutsideBodyEssentials = new(StringComparer.OrdinalIgnoreCase)
        {
            "html", "head", "title", "meta", "link", "base"
        };

        private static readonly Regex Base64PayloadRegex = new(
            @"(data:(?:[a-zA-Z0-9.+\-\/]+(?:\s*;\s*[a-zA-Z0-9\-=+.]+)*)?\s*;\s*base64,)(\s*[A-Za-z0-9+\/=_-]{24,})",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex CssSelectorRegex = new(
            @"(?:^|\}|\n)\s*([^{}@/\r\n][^{};\r\n]{0,60}?)\s*\{",
            RegexOptions.Compiled);

        public DocumentStructureMap Analyze(string? rawText, string? language, string? title = null)
        {
            string norm = DiffAndPatchService.NormalizeLineEndings(rawText);
            string lang = (language ?? "plaintext").Trim().ToLowerInvariant();
            int[] lineStarts = ComputeLineStarts(norm);
            int totalLines = lineStarts.Length;

            var b64Matches = Base64PayloadRegex.Matches(norm);
            int b64Chars = 0;
            foreach (Match m in b64Matches)
            {
                b64Chars += m.Groups[2].Length;
            }
            int effectiveChars = Math.Max(0, norm.Length - b64Chars);

            if (lang is "html" or "xml")
            {
                return AnalyzeMarkupDocument(norm, lang, title ?? "document.html", lineStarts, b64Matches.Count, b64Chars, effectiveChars);
            }

            if (lang is "css" or "scss" or "less" or
                "javascript" or "typescript" or "csharp" or "cpp" or "rust" or "go" or
                "java" or "kotlin" or "swift" or "dart" or "php" or "wgsl" or "graphql")
            {
                return AnalyzeBraceScopedDocument(norm, lang, title ?? "source", lineStarts, effectiveChars);
            }

            if (lang is "python" or "yaml")
            {
                return AnalyzeIndentScopedDocument(norm, lang, title ?? "source", lineStarts, effectiveChars);
            }

            if (lang is "markdown" or "ini")
            {
                return AnalyzeSectionScopedDocument(norm, lang, title ?? "document", lineStarts, effectiveChars);
            }

            return AnalyzeParagraphChunkFallback(norm, lang, title ?? "document", lineStarts, effectiveChars);
        }

        /// <summary>
        /// Replaces inline base64 payloads inside a chunk with short deterministic tokens (__MINK_B64_0__)
        /// before sending the chunk to a worker LLM, and restores them byte-for-byte afterward.
        /// </summary>
        public static (string MaskedText, Dictionary<string, string> Vault) MaskBase64Payloads(string chunkText)
        {
            var vault = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrEmpty(chunkText) || chunkText.IndexOf("base64,", StringComparison.OrdinalIgnoreCase) < 0)
            {
                return (chunkText, vault);
            }

            int idx = 0;
            string masked = Base64PayloadRegex.Replace(chunkText, m =>
            {
                string header = m.Groups[1].Value;
                string payload = m.Groups[2].Value;
                string trimmedPayload = payload.TrimStart();
                string preview = trimmedPayload.Length >= 4 ? trimmedPayload[..4] : trimmedPayload;
                string token = $"__MINK_B64_KEEP_{idx++}_{preview}__";
                vault[token] = payload;
                return header + token;
            });

            return (masked, vault);
        }

        public static string UnmaskBase64Payloads(string workerOutput, Dictionary<string, string> vault)
        {
            if (vault.Count == 0 || string.IsNullOrEmpty(workerOutput))
            {
                return workerOutput;
            }

            string restored = workerOutput;
            foreach (var kvp in vault)
            {
                restored = restored.Replace(kvp.Key, kvp.Value, StringComparison.Ordinal);
            }
            return restored;
        }

        /// <summary>
        /// Splices multiple updated chunk strings back into the normalized full document
        /// in strictly descending offset order, guaranteeing non-overlapping structural isolation.
        /// </summary>
        public static string ApplyChunkReplacements(
            DocumentStructureMap map,
            IReadOnlyDictionary<string, string> updatedChunkContents)
        {
            if (updatedChunkContents.Count == 0)
            {
                return map.NormalizedText;
            }

            var edits = new List<(int Start, int End, string Replacement)>();
            foreach (var kvp in updatedChunkContents)
            {
                var chunk = map.FindChunk(kvp.Key);
                if (chunk == null) continue;
                edits.Add((chunk.StartIndex, chunk.EndIndex, DiffAndPatchService.NormalizeLineEndings(kvp.Value)));
            }

            if (edits.Count == 0)
            {
                return map.NormalizedText;
            }

            // Sort ascending first to filter any accidental parent+child overlap (prefer finer-grained or earlier non-overlapping)
            edits.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));
            var nonOverlapping = new List<(int Start, int End, string Replacement)>();
            int cursor = -1;
            foreach (var e in edits)
            {
                if (e.Start >= cursor)
                {
                    nonOverlapping.Add(e);
                    cursor = e.End;
                }
            }

            var sb = new StringBuilder(map.NormalizedText);
            for (int i = nonOverlapping.Count - 1; i >= 0; i--)
            {
                var (start, end, replacement) = nonOverlapping[i];
                int clampedStart = Math.Clamp(start, 0, sb.Length);
                int clampedEnd = Math.Clamp(end, clampedStart, sb.Length);
                sb.Remove(clampedStart, clampedEnd - clampedStart);
                sb.Insert(clampedStart, replacement);
            }

            return sb.ToString();
        }

        // ==================== 1. HTML / XML / SVG PROCEDURAL DOM CENSUS ====================

        private sealed class HtmlNodeSpan
        {
            public string TagName { get; init; } = "";
            public string RawOpenTag { get; init; } = "";
            public int OpenStart { get; init; }
            public int OpenEnd { get; init; }
            public int CloseStart { get; set; }
            public int CloseEnd { get; set; }
            public int Depth { get; init; }
            public HtmlNodeSpan? Parent { get; init; }
            public List<HtmlNodeSpan> Children { get; } = new();
        }

        private static DocumentStructureMap AnalyzeMarkupDocument(
            string text,
            string lang,
            string title,
            int[] lineStarts,
            int b64Count,
            int b64Chars,
            int effectiveChars)
        {
            var roots = ParseMarkupTree(text);
            HtmlNodeSpan? htmlNode = FindFirstTag(roots, "html");
            var topSearchPool = htmlNode != null ? htmlNode.Children : roots;

            HtmlNodeSpan? headNode = FindFirstTag(topSearchPool, "head");
            HtmlNodeSpan? bodyNode = FindFirstTag(topSearchPool, "body");

            var chunks = new List<DocumentChunk>();
            int isolatedRangeChars = 0;

            // 1. Inspect <head>: check everything inside <head> all the way down EXCEPT <style>;
            //    for <style>, simply record whether <style> exists and its char count (plus selector hint).
            var styleNodes = new List<HtmlNodeSpan>();
            int headNonStyleItems = 0;
            int headNonStyleChars = 0;

            if (headNode != null)
            {
                CollectHeadInventory(headNode, styleNodes, ref headNonStyleItems, ref headNonStyleChars);

                // Expose <head> metadata shell (or full head if small & style-free) as an addressable chunk if metadata edits are requested
                int headInnerStart = headNode.OpenEnd;
                int headInnerEnd = headNode.CloseStart >= headNode.OpenEnd ? headNode.CloseStart : headNode.CloseEnd;

                if (styleNodes.Count == 0)
                {
                    var headChunk = MakeChunk(
                        text,
                        lineStarts,
                        "head-meta",
                        "head",
                        $"<head> metadata ({headNonStyleItems} element(s))",
                        headNode.OpenStart,
                        headNode.CloseEnd,
                        $"Contains {headNonStyleItems} non-style element(s); no <style> block inside <head>.");
                    chunks.Add(headChunk);
                }
                else
                {
                    // Create addressable chunks for segments before/between/after <style> inside <head> if non-empty,
                    // and discrete chunks for each <style> block
                    int segCursor = headInnerStart;
                    int metaSegIndex = 1;
                    for (int s = 0; s < styleNodes.Count; s++)
                    {
                        var stNode = styleNodes[s];
                        if (stNode.OpenStart > segCursor && !string.IsNullOrWhiteSpace(text[segCursor..stNode.OpenStart]))
                        {
                            chunks.Add(MakeChunk(
                                text,
                                lineStarts,
                                metaSegIndex == 1 ? "head-meta" : $"head-meta-{metaSegIndex}",
                                "head-meta",
                                $"<head> metadata segment #{metaSegIndex}",
                                segCursor,
                                stNode.OpenStart,
                                "Titles, meta tags, and external links inside <head>"));
                            metaSegIndex++;
                        }

                        string selectorsPreview = SummarizeCssSelectors(text[stNode.OpenEnd..Math.Max(stNode.OpenEnd, stNode.CloseStart)]);
                        var styleChunk = MakeChunk(
                            text,
                            lineStarts,
                            styleNodes.Count == 1 ? "head-style" : $"head-style-{s + 1}",
                            "style",
                            styleNodes.Count == 1 ? "<style> (in <head>)" : $"<style #{s + 1}> (in <head>)",
                            stNode.OpenStart,
                            stNode.CloseEnd,
                            selectorsPreview);
                        chunks.Add(styleChunk);
                        isolatedRangeChars += styleChunk.RawCharCount;
                        segCursor = stNode.CloseEnd;
                    }

                    if (headInnerEnd > segCursor && !string.IsNullOrWhiteSpace(text[segCursor..headInnerEnd]))
                    {
                        chunks.Add(MakeChunk(
                            text,
                            lineStarts,
                            metaSegIndex == 1 ? "head-meta" : $"head-meta-{metaSegIndex}",
                            "head-meta",
                            $"<head> metadata segment #{metaSegIndex}",
                            segCursor,
                            headInnerEnd,
                            "Titles, meta tags, and external links inside <head>"));
                    }
                }
            }

            // 2. Inspect <body>: count top-level children, each child's char count, and total chars in <body>
            int bodyTopLevelCount = 0;
            int bodyTotalChars = 0;

            if (bodyNode != null)
            {
                bodyTotalChars = bodyNode.CloseEnd - bodyNode.OpenStart;
                bodyTopLevelCount = bodyNode.Children.Count;

                if (bodyNode.Children.Count == 0)
                {
                    var emptyBodyChunk = MakeChunk(
                        text,
                        lineStarts,
                        "body-main",
                        "body",
                        "<body> (no child elements yet)",
                        bodyNode.OpenStart,
                        bodyNode.CloseEnd,
                        "Entire <body> container");
                    chunks.Add(emptyBodyChunk);
                    isolatedRangeChars += emptyBodyChunk.RawCharCount;
                }
                else
                {
                    for (int i = 0; i < bodyNode.Children.Count; i++)
                    {
                        var child = bodyNode.Children[i];
                        string descriptor = DescribeHtmlOpenTag(child.TagName, child.RawOpenTag);
                        string chunkId = $"body-{i + 1}";
                        var bodyChildChunk = MakeChunk(
                            text,
                            lineStarts,
                            chunkId,
                            "body-child",
                            $"body > {descriptor}",
                            child.OpenStart,
                            child.CloseEnd,
                            $"Top-level <body> child #{i + 1} of {bodyNode.Children.Count}");
                        chunks.Add(bodyChildChunk);
                        isolatedRangeChars += bodyChildChunk.RawCharCount;
                    }
                }
            }

            // 3. Elements outside <body> that aren't head, title, meta, link, doctype, or <html> open/close tags
            var strayNodes = new List<HtmlNodeSpan>();
            foreach (var top in topSearchPool)
            {
                if (top == headNode || top == bodyNode) continue;
                if (AllowedOutsideBodyEssentials.Contains(top.TagName)) continue;
                strayNodes.Add(top);
            }
            if (htmlNode != null)
            {
                foreach (var root in roots)
                {
                    if (root == htmlNode) continue;
                    if (AllowedOutsideBodyEssentials.Contains(root.TagName)) continue;
                    strayNodes.Add(root);
                }
            }

            int strayTotalChars = 0;
            for (int i = 0; i < strayNodes.Count; i++)
            {
                var stray = strayNodes[i];
                if (string.Equals(stray.TagName, "style", StringComparison.OrdinalIgnoreCase))
                {
                    styleNodes.Add(stray);
                }

                string desc = DescribeHtmlOpenTag(stray.TagName, stray.RawOpenTag);
                var strayChunk = MakeChunk(
                    text,
                    lineStarts,
                    $"outside-{i + 1}",
                    "outside-body",
                    $"outside-body > {desc}",
                    stray.OpenStart,
                    stray.CloseEnd,
                    "Element outside <body> (non-essential/script/extra block)");
                chunks.Add(strayChunk);
                strayTotalChars += strayChunk.RawCharCount;
                isolatedRangeChars += strayChunk.RawCharCount;
            }

            // If HTML fragment has neither <head> nor <body> (e.g. partial template or SVG), ensure top-level roots are chunked
            if (headNode == null && bodyNode == null && chunks.Count == 0 && roots.Count > 0)
            {
                for (int i = 0; i < roots.Count; i++)
                {
                    var r = roots[i];
                    string desc = DescribeHtmlOpenTag(r.TagName, r.RawOpenTag);
                    chunks.Add(MakeChunk(
                        text,
                        lineStarts,
                        $"root-{i + 1}",
                        "markup-root",
                        desc,
                        r.OpenStart,
                        r.CloseEnd,
                        $"Top-level markup element #{i + 1}"));
                }
            }

            if (chunks.Count == 0 && text.Length > 0)
            {
                chunks.Add(MakeChunk(text, lineStarts, "doc-full", "document", title, 0, text.Length, "Entire document"));
            }

            int styleTotalChars = styleNodes.Sum(s => Math.Max(0, s.CloseEnd - s.OpenStart));
            int remainingEssentialsChars = Math.Max(0, text.Length - isolatedRangeChars);

            var census = new HtmlCensusSummary
            {
                HasHead = headNode != null,
                HeadNonStyleItemCount = headNonStyleItems,
                HeadNonStyleCharCount = headNonStyleChars,
                HasStyle = styleNodes.Count > 0,
                StyleBlockCount = styleNodes.Count,
                StyleTotalCharCount = styleTotalChars,
                HasBody = bodyNode != null,
                BodyTopLevelChildCount = bodyTopLevelCount,
                BodyTotalCharCount = bodyTotalChars,
                StrayOutsideBodyCount = strayNodes.Count,
                StrayOutsideBodyCharCount = strayTotalChars,
                RemainingStructuralEssentialsCharCount = remainingEssentialsChars,
                EmbeddedBase64BlobCount = b64Count,
                EmbeddedBase64TotalCharCount = b64Chars
            };

            var outline = new StringBuilder();
            outline.AppendLine($"Document: `{title}` ({lang.ToUpperInvariant()}) — {text.Length:N0} raw chars ({effectiveChars:N0} non-base64 chars), {lineStarts.Length} lines");
            outline.AppendLine("HTML Structural Census:");
            outline.AppendLine($"  • <head>: present={census.HasHead}, non-style descendants={census.HeadNonStyleItemCount} ({census.HeadNonStyleCharCount:N0} chars)");
            outline.AppendLine($"  • <style>: exists={census.HasStyle}, count={census.StyleBlockCount}, total={census.StyleTotalCharCount:N0} chars");
            outline.AppendLine($"  • <body>: present={census.HasBody}, top-level children={census.BodyTopLevelChildCount}, total={census.BodyTotalCharCount:N0} chars");
            outline.AppendLine($"  • Outside-<body> non-essential elements: count={census.StrayOutsideBodyCount}, total={census.StrayOutsideBodyCharCount:N0} chars");
            outline.AppendLine($"  • Remaining structural essentials (doctype/html/head/title/meta/link/body shell): {census.RemainingStructuralEssentialsCharCount:N0} chars");
            if (b64Count > 0)
            {
                outline.AppendLine($"  • Embedded Base64 payloads: {b64Count} blob(s) ({b64Chars:N0} chars, automatically masked during worker edits)");
            }
            outline.AppendLine();
            outline.AppendLine("Addressable Chunks (assign workers ONLY to relevant chunk IDs):");
            foreach (var c in chunks)
            {
                string extra = string.IsNullOrEmpty(c.MetadataNote) ? "" : $" — {c.MetadataNote}";
                outline.AppendLine($"  [{c.Id}] {c.Label} | lines {c.StartLine}-{c.EndLine} | {c.RawCharCount:N0} chars ({c.EffectiveCharCount:N0} effective){extra}");
            }

            return new DocumentStructureMap
            {
                Language = lang,
                NormalizedText = text,
                TotalChars = text.Length,
                EffectiveChars = effectiveChars,
                TotalLines = lineStarts.Length,
                HtmlCensus = census,
                Chunks = chunks,
                CompactOutlineForOrchestrator = outline.ToString().TrimEnd()
            };
        }

        private static void CollectHeadInventory(
            HtmlNodeSpan headNode,
            List<HtmlNodeSpan> styleNodes,
            ref int nonStyleCount,
            ref int nonStyleChars)
        {
            int countAcc = 0;
            int charsAcc = 0;

            void Walk(HtmlNodeSpan parent)
            {
                foreach (var child in parent.Children)
                {
                    if (string.Equals(child.TagName, "style", StringComparison.OrdinalIgnoreCase))
                    {
                        styleNodes.Add(child);
                        continue; // Do not descend into <style>
                    }

                    countAcc++;
                    if (child.Children.Count == 0)
                    {
                        charsAcc += Math.Max(0, child.CloseEnd - child.OpenStart);
                    }
                    else
                    {
                        charsAcc += Math.Max(0, child.OpenEnd - child.OpenStart) + Math.Max(0, child.CloseEnd - child.CloseStart);
                        Walk(child);
                    }
                }
            }

            Walk(headNode);
            nonStyleCount += countAcc;
            nonStyleChars += charsAcc;
        }

        private static HtmlNodeSpan? FindFirstTag(List<HtmlNodeSpan> nodes, string tagName)
        {
            return nodes.FirstOrDefault(n => string.Equals(n.TagName, tagName, StringComparison.OrdinalIgnoreCase));
        }

        private static List<HtmlNodeSpan> ParseMarkupTree(string text)
        {
            var roots = new List<HtmlNodeSpan>();
            var stack = new Stack<HtmlNodeSpan>();
            int i = 0;
            int len = text.Length;

            while (i < len)
            {
                int lt = text.IndexOf('<', i);
                if (lt < 0) break;

                // HTML comment <!-- ... -->
                if (lt + 3 < len && text[lt + 1] == '!' && text[lt + 2] == '-' && text[lt + 3] == '-')
                {
                    int endComment = text.IndexOf("-->", lt + 4, StringComparison.Ordinal);
                    i = endComment >= 0 ? endComment + 3 : len;
                    continue;
                }

                // Doctype / CDATA / Processing Instruction <!DOCTYPE ...> or <?xml ...?>
                if (lt + 1 < len && (text[lt + 1] == '!' || text[lt + 1] == '?'))
                {
                    int gt = FindTagEnd(text, lt + 2);
                    i = gt >= 0 ? gt + 1 : len;
                    continue;
                }

                // Closing tag </tag>
                if (lt + 1 < len && text[lt + 1] == '/')
                {
                    int gt = FindTagEnd(text, lt + 2);
                    if (gt < 0) break;
                    string closeName = ReadTagName(text, lt + 2, gt);
                    if (!string.IsNullOrEmpty(closeName))
                    {
                        // Pop matching open tag if present on stack
                        if (stack.Any(s => string.Equals(s.TagName, closeName, StringComparison.OrdinalIgnoreCase)))
                        {
                            while (stack.Count > 0)
                            {
                                var popped = stack.Pop();
                                popped.CloseStart = lt;
                                popped.CloseEnd = gt + 1;
                                if (string.Equals(popped.TagName, closeName, StringComparison.OrdinalIgnoreCase))
                                {
                                    break;
                                }
                            }
                        }
                    }
                    i = gt + 1;
                    continue;
                }

                // Opening tag <tag ...>
                if (lt + 1 < len && char.IsLetter(text[lt + 1]))
                {
                    int gt = FindTagEnd(text, lt + 1);
                    if (gt < 0) break;
                    string tagName = ReadTagName(text, lt + 1, gt);
                    string rawOpen = text[lt..(gt + 1)];
                    bool selfClosing = rawOpen.EndsWith("/>", StringComparison.Ordinal) || VoidHtmlTags.Contains(tagName);

                    var parent = stack.Count > 0 ? stack.Peek() : null;
                    var node = new HtmlNodeSpan
                    {
                        TagName = tagName,
                        RawOpenTag = rawOpen,
                        OpenStart = lt,
                        OpenEnd = gt + 1,
                        CloseStart = lt,
                        CloseEnd = gt + 1,
                        Depth = stack.Count,
                        Parent = parent
                    };

                    if (parent != null)
                    {
                        parent.Children.Add(node);
                    }
                    else
                    {
                        roots.Add(node);
                    }

                    // Raw text elements (<script> / <style>): jump straight to matching </script> or </style>
                    if (!selfClosing && (string.Equals(tagName, "script", StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(tagName, "style", StringComparison.OrdinalIgnoreCase)))
                    {
                        string closeNeedle = $"</{tagName}";
                        int closeIdx = text.IndexOf(closeNeedle, gt + 1, StringComparison.OrdinalIgnoreCase);
                        if (closeIdx >= 0)
                        {
                            int closeGt = FindTagEnd(text, closeIdx + closeNeedle.Length);
                            node.CloseStart = closeIdx;
                            node.CloseEnd = closeGt >= 0 ? closeGt + 1 : len;
                            i = node.CloseEnd;
                            continue;
                        }
                    }

                    if (!selfClosing)
                    {
                        stack.Push(node);
                    }

                    i = gt + 1;
                    continue;
                }

                i = lt + 1;
            }

            while (stack.Count > 0)
            {
                var unclosed = stack.Pop();
                unclosed.CloseStart = len;
                unclosed.CloseEnd = len;
            }

            return roots;
        }

        private static int FindTagEnd(string text, int start)
        {
            char quote = '\0';
            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '>')
                {
                    return i;
                }
            }
            return -1;
        }

        private static string ReadTagName(string text, int start, int maxEnd)
        {
            int p = start;
            while (p < maxEnd && char.IsWhiteSpace(text[p])) p++;
            int nameStart = p;
            while (p < maxEnd && (char.IsLetterOrDigit(text[p]) || text[p] is '-' or ':' or '_')) p++;
            return p > nameStart ? text[nameStart..p] : "";
        }

        private static string DescribeHtmlOpenTag(string tagName, string rawOpenTag)
        {
            var sb = new StringBuilder(tagName.ToLowerInvariant());
            var idMatch = Regex.Match(rawOpenTag, @"\bid\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (idMatch.Success)
            {
                sb.Append('#').Append(idMatch.Groups[1].Value.Trim());
            }

            var classMatch = Regex.Match(rawOpenTag, @"\bclass\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            if (classMatch.Success)
            {
                var classes = classMatch.Groups[1].Value
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Take(2);
                foreach (string cls in classes)
                {
                    sb.Append('.').Append(cls);
                }
            }
            return sb.ToString();
        }

        private static string SummarizeCssSelectors(string cssContent)
        {
            if (string.IsNullOrWhiteSpace(cssContent)) return "Empty stylesheet";
            var matches = CssSelectorRegex.Matches(cssContent);
            if (matches.Count == 0) return "Stylesheet rules";

            var sample = matches
                .Cast<Match>()
                .Select(m => Regex.Replace(m.Groups[1].Value.Trim(), @"\s+", " "))
                .Where(s => s.Length > 0 && s.Length <= 36)
                .Distinct()
                .Take(6)
                .ToList();

            return sample.Count > 0
                ? $"{matches.Count} rule(s), e.g. {string.Join(", ", sample)}"
                : $"{matches.Count} rule(s)";
        }

        // ==================== 2. BRACE-SCOPED CODE & CSS ANALYZER ====================

        private static DocumentStructureMap AnalyzeBraceScopedDocument(
            string text,
            string lang,
            string title,
            int[] lineStarts,
            int effectiveChars)
        {
            var rawBlocks = new List<(int Start, int End, string Header)>();
            int depth = 0;
            int topBlockStart = -1;
            int lastBlockEnd = 0;
            int i = 0;
            int len = text.Length;

            while (i < len)
            {
                char c = text[i];

                // Line comment //
                if (c == '/' && i + 1 < len && text[i + 1] == '/')
                {
                    int nl = text.IndexOf('\n', i + 2);
                    i = nl >= 0 ? nl + 1 : len;
                    continue;
                }

                // Block comment /* ... */
                if (c == '/' && i + 1 < len && text[i + 1] == '*')
                {
                    int endC = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = endC >= 0 ? endC + 2 : len;
                    continue;
                }

                // String literals
                if (c is '"' or '\'' or '`')
                {
                    char q = c;
                    i++;
                    while (i < len)
                    {
                        if (text[i] == '\\') { i += 2; continue; }
                        if (text[i] == q) { i++; break; }
                        i++;
                    }
                    continue;
                }

                if (c == '{')
                {
                    if (depth == 0)
                    {
                        // Walk back to start of signature/declaration after lastBlockEnd
                        int sigStart = FindDeclarationStart(text, lastBlockEnd, i);
                        topBlockStart = sigStart;
                    }
                    depth++;
                }
                else if (c == '}')
                {
                    if (depth > 0)
                    {
                        depth--;
                        if (depth == 0 && topBlockStart >= 0)
                        {
                            int blockEnd = i + 1;
                            if (blockEnd < len && text[blockEnd] == ';') blockEnd++;
                            string header = ExtractCleanSignature(text, topBlockStart, blockEnd);
                            rawBlocks.Add((topBlockStart, blockEnd, header));
                            lastBlockEnd = blockEnd;
                            topBlockStart = -1;
                        }
                    }
                }

                i++;
            }

            // Group tiny adjacent blocks (e.g. small CSS rules) into ~1,800-char logical chunks so we don't spawn 60 tiny workers
            var chunks = CoalesceBlocksIntoChunks(text, lineStarts, rawBlocks, targetMinChars: 900, targetMaxChars: 3400, category: lang);
            return BuildGenericMap(text, lang, title, lineStarts, effectiveChars, "Brace-Scoped Structural Outline", chunks);
        }

        private static int FindDeclarationStart(string text, int floor, int bracePos)
        {
            // Look backwards from bracePos to last blank line or statement terminator at depth 0
            int p = bracePos - 1;
            while (p > floor)
            {
                if (text[p] == ';' && (p + 1 >= bracePos || text[p + 1] == '\n' || char.IsWhiteSpace(text[p + 1])))
                {
                    int next = p + 1;
                    while (next < bracePos && char.IsWhiteSpace(text[next])) next++;
                    return next;
                }
                if (text[p] == '\n' && p - 1 >= floor && text[p - 1] == '\n')
                {
                    int next = p + 1;
                    while (next < bracePos && (text[next] == ' ' || text[next] == '\t')) next++;
                    return next;
                }
                p--;
            }

            int start = floor;
            while (start < bracePos && char.IsWhiteSpace(text[start])) start++;
            return start;
        }

        private static string ExtractCleanSignature(string text, int start, int end)
        {
            int brace = text.IndexOf('{', start);
            int cap = brace > start && brace < end ? brace : Math.Min(end, start + 90);
            string raw = Regex.Replace(text[start..cap].Trim(), @"\s+", " ");
            if (raw.Length > 72) raw = raw[..69] + "...";
            return string.IsNullOrWhiteSpace(raw) ? "block" : raw;
        }

        // ==================== 3. INDENT-SCOPED ANALYZER (PYTHON / YAML) ====================

        private static DocumentStructureMap AnalyzeIndentScopedDocument(
            string text,
            string lang,
            string title,
            int[] lineStarts,
            int effectiveChars)
        {
            string[] lines = text.Split('\n');
            var rawBlocks = new List<(int Start, int End, string Header)>();
            int currentStart = 0;
            string currentHeader = "module header / imports";

            for (int l = 0; l < lines.Length; l++)
            {
                string line = lines[l];
                string trimmed = line.TrimStart();
                if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;

                bool isColZero = line.Length > 0 && !char.IsWhiteSpace(line[0]);
                bool isTopDef = lang == "python"
                    ? isColZero && (trimmed.StartsWith("def ", StringComparison.Ordinal) ||
                                    trimmed.StartsWith("async def ", StringComparison.Ordinal) ||
                                    trimmed.StartsWith("class ", StringComparison.Ordinal) ||
                                    trimmed.StartsWith("@", StringComparison.Ordinal))
                    : isColZero && trimmed.Contains(':');

                // If decorator line in Python, keep together with following def/class
                if (isTopDef && l > 0)
                {
                    string prevTrimmed = lines[l - 1].TrimStart();
                    if (lang == "python" && prevTrimmed.StartsWith('@')) continue;

                    int lineOffset = lineStarts[l];
                    if (lineOffset > currentStart && !string.IsNullOrWhiteSpace(text[currentStart..lineOffset]))
                    {
                        rawBlocks.Add((currentStart, lineOffset, currentHeader));
                    }
                    currentStart = lineOffset;
                    currentHeader = trimmed.Length > 68 ? trimmed[..65] + "..." : trimmed;
                }
            }

            if (text.Length > currentStart)
            {
                rawBlocks.Add((currentStart, text.Length, currentHeader));
            }

            var chunks = CoalesceBlocksIntoChunks(text, lineStarts, rawBlocks, targetMinChars: 800, targetMaxChars: 3400, category: lang);
            return BuildGenericMap(text, lang, title, lineStarts, effectiveChars, "Indentation-Scoped Structural Outline", chunks);
        }

        // ==================== 4. SECTION-SCOPED ANALYZER (MARKDOWN / INI / TOML) ====================

        private static DocumentStructureMap AnalyzeSectionScopedDocument(
            string text,
            string lang,
            string title,
            int[] lineStarts,
            int effectiveChars)
        {
            string[] lines = text.Split('\n');
            var rawBlocks = new List<(int Start, int End, string Header)>();
            int currentStart = 0;
            string currentHeader = "Document Intro";
            bool inFence = false;

            for (int l = 0; l < lines.Length; l++)
            {
                string trimmed = lines[l].Trim();
                if (lang == "markdown" && (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal)))
                {
                    inFence = !inFence;
                    continue;
                }
                if (inFence) continue;

                bool isHeading = lang == "markdown"
                    ? (trimmed.StartsWith("# ", StringComparison.Ordinal) ||
                       trimmed.StartsWith("## ", StringComparison.Ordinal) ||
                       trimmed.StartsWith("### ", StringComparison.Ordinal))
                    : (trimmed.StartsWith('[') && trimmed.EndsWith(']') && trimmed.Length > 2);

                if (isHeading && l > 0)
                {
                    int lineOffset = lineStarts[l];
                    if (lineOffset > currentStart && !string.IsNullOrWhiteSpace(text[currentStart..lineOffset]))
                    {
                        rawBlocks.Add((currentStart, lineOffset, currentHeader));
                    }
                    currentStart = lineOffset;
                    currentHeader = trimmed.Length > 68 ? trimmed[..65] + "..." : trimmed;
                }
            }

            if (text.Length > currentStart)
            {
                rawBlocks.Add((currentStart, text.Length, currentHeader));
            }

            var chunks = CoalesceBlocksIntoChunks(text, lineStarts, rawBlocks, targetMinChars: 800, targetMaxChars: 3500, category: lang);
            return BuildGenericMap(text, lang, title, lineStarts, effectiveChars, "Section Structural Outline", chunks);
        }

        // ==================== 5. UNIVERSAL PARAGRAPH / STATEMENT FALLBACK ====================

        private static DocumentStructureMap AnalyzeParagraphChunkFallback(
            string text,
            string lang,
            string title,
            int[] lineStarts,
            int effectiveChars)
        {
            var rawBlocks = new List<(int Start, int End, string Header)>();
            int pos = 0;
            int idx = 1;

            while (pos < text.Length)
            {
                int nextSplit = text.IndexOf("\n\n", pos, StringComparison.Ordinal);
                int end = nextSplit >= 0 ? nextSplit + 2 : text.Length;
                string snippet = text[pos..Math.Min(end, pos + 60)].Trim();
                snippet = Regex.Replace(snippet, @"\s+", " ");
                rawBlocks.Add((pos, end, string.IsNullOrEmpty(snippet) ? $"Block #{idx}" : snippet));
                pos = end;
                idx++;
            }

            var chunks = CoalesceBlocksIntoChunks(text, lineStarts, rawBlocks, targetMinChars: 1200, targetMaxChars: 3200, category: lang);
            return BuildGenericMap(text, lang, title, lineStarts, effectiveChars, "Chunked Document Outline", chunks);
        }

        private static List<DocumentChunk> CoalesceBlocksIntoChunks(
            string text,
            int[] lineStarts,
            List<(int Start, int End, string Header)> rawBlocks,
            int targetMinChars,
            int targetMaxChars,
            string category)
        {
            var chunks = new List<DocumentChunk>();
            if (rawBlocks.Count == 0)
            {
                if (text.Length > 0)
                {
                    chunks.Add(MakeChunk(text, lineStarts, "chunk-1", category, "Full Document", 0, text.Length, ""));
                }
                return chunks;
            }

            // Include any leading preamble before first block
            var expanded = new List<(int Start, int End, string Header)>();
            if (rawBlocks[0].Start > 0 && !string.IsNullOrWhiteSpace(text[..rawBlocks[0].Start]))
            {
                expanded.Add((0, rawBlocks[0].Start, "preamble / imports"));
            }

            for (int i = 0; i < rawBlocks.Count; i++)
            {
                if (i > 0 && rawBlocks[i].Start > rawBlocks[i - 1].End &&
                    !string.IsNullOrWhiteSpace(text[rawBlocks[i - 1].End..rawBlocks[i].Start]))
                {
                    expanded.Add((rawBlocks[i - 1].End, rawBlocks[i].Start, "interstitial declarations"));
                }
                expanded.Add(rawBlocks[i]);
            }

            if (expanded[^1].End < text.Length && !string.IsNullOrWhiteSpace(text[expanded[^1].End..]))
            {
                expanded.Add((expanded[^1].End, text.Length, "trailing declarations"));
            }

            int groupStart = expanded[0].Start;
            int groupEnd = expanded[0].End;
            var headers = new List<string> { expanded[0].Header };
            int chunkNum = 1;

            for (int i = 1; i < expanded.Count; i++)
            {
                var next = expanded[i];
                int currentLen = groupEnd - groupStart;
                int combinedLen = next.End - groupStart;

                if (currentLen < targetMinChars && combinedLen <= targetMaxChars)
                {
                    groupEnd = next.End;
                    if (headers.Count < 3) headers.Add(next.Header);
                }
                else
                {
                    string label = string.Join(" + ", headers);
                    chunks.Add(MakeChunk(text, lineStarts, $"chunk-{chunkNum++}", category, label, groupStart, groupEnd, ""));
                    groupStart = next.Start;
                    groupEnd = next.End;
                    headers.Clear();
                    headers.Add(next.Header);
                }
            }

            string finalLabel = string.Join(" + ", headers);
            chunks.Add(MakeChunk(text, lineStarts, $"chunk-{chunkNum}", category, finalLabel, groupStart, groupEnd, ""));
            return chunks;
        }

        private static DocumentStructureMap BuildGenericMap(
            string text,
            string lang,
            string title,
            int[] lineStarts,
            int effectiveChars,
            string heading,
            List<DocumentChunk> chunks)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Document: `{title}` ({lang.ToUpperInvariant()}) — {text.Length:N0} chars, {lineStarts.Length} lines");
            sb.AppendLine($"{heading} ({chunks.Count} addressable chunk(s)):");
            foreach (var c in chunks)
            {
                sb.AppendLine($"  [{c.Id}] {c.Label} | lines {c.StartLine}-{c.EndLine} | {c.RawCharCount:N0} chars");
            }

            return new DocumentStructureMap
            {
                Language = lang,
                NormalizedText = text,
                TotalChars = text.Length,
                EffectiveChars = effectiveChars,
                TotalLines = lineStarts.Length,
                Chunks = chunks,
                CompactOutlineForOrchestrator = sb.ToString().TrimEnd()
            };
        }

        private static DocumentChunk MakeChunk(
            string fullText,
            int[] lineStarts,
            string id,
            string category,
            string label,
            int startIdx,
            int endIdx,
            string note)
        {
            int s = Math.Clamp(startIdx, 0, fullText.Length);
            int e = Math.Clamp(endIdx, s, fullText.Length);
            string slice = fullText[s..e];

            int b64Removed = 0;
            if (slice.IndexOf("base64,", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                foreach (Match m in Base64PayloadRegex.Matches(slice))
                {
                    b64Removed += m.Groups[2].Length;
                }
            }

            int startLine = GetLineForOffset(lineStarts, s);
            int endLine = GetLineForOffset(lineStarts, Math.Max(s, e - 1));

            return new DocumentChunk
            {
                Id = id,
                Category = category,
                Label = label,
                StartIndex = s,
                EndIndex = e,
                StartLine = startLine,
                EndLine = endLine,
                EffectiveCharCount = Math.Max(0, (e - s) - b64Removed),
                MetadataNote = note
            };
        }

        private static int[] ComputeLineStarts(string normText)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < normText.Length; i++)
            {
                if (normText[i] == '\n')
                {
                    starts.Add(i + 1);
                }
            }
            return starts.ToArray();
        }

        private static int GetLineForOffset(int[] lineStarts, int offset)
        {
            int idx = Array.BinarySearch(lineStarts, offset);
            return idx >= 0 ? idx + 1 : ~idx;
        }
    }
}

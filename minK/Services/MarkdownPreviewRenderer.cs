using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace mink.Services
{
    /// <summary>
    /// Fast, zero-dependency offline GitHub-Flavored Markdown (GFM) to HTML renderer.
    /// Emits data-source-line attributes on block elements so "Inspect in Editor" jumps directly to Markdown lines.
    /// </summary>
    public static class MarkdownPreviewRenderer
    {
        private static readonly Regex FenceOpenRegex = new(@"^ {0,3}(`{3,}|~{3,})\s*([^\s`~]*).*$", RegexOptions.Compiled);
        private static readonly Regex AtxHeadingRegex = new(@"^ {0,3}(#{1,6})[ \t]+(.+?)(?:[ \t]+#+[ \t]*)?$", RegexOptions.Compiled);
        private static readonly Regex SetextH1Regex = new(@"^ {0,3}=+[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex SetextH2Regex = new(@"^ {0,3}-{2,}[ \t]*$", RegexOptions.Compiled);
        private static readonly Regex HrRegex = new(@"^ {0,3}(?:(?:\*[ \t]*){3,}|(?:-[ \t]*){3,}|(?:_[ \t]*){3,})$", RegexOptions.Compiled);
        private static readonly Regex BlockquoteRegex = new(@"^ {0,3}> ?(.*)$", RegexOptions.Compiled);
        private static readonly Regex ListItemRegex = new(@"^( *)([-*+]|\d+[.)])[ \t]+(.*)$", RegexOptions.Compiled);
        private static readonly Regex TaskBoxRegex = new(@"^\[([ xX])\][ \t]+(.*)$", RegexOptions.Compiled);
        private static readonly Regex TableDelimiterCellRegex = new(@"^:?-{2,}:?$", RegexOptions.Compiled);
        private static readonly Regex AlertHeaderRegex = new(@"^\[!(NOTE|TIP|IMPORTANT|WARNING|CAUTION)\][ \t]*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private static readonly Regex RawHtmlBlockStartRegex = new(
            @"^ {0,3}(?:<!--|</?(?:h[1-6]|div|p|table|thead|tbody|tr|th|td|ul|ol|li|dl|dt|dd|blockquote|pre|hr|br|img|svg|details|summary|section|article|header|footer|nav|aside|figure|figcaption|picture|video|audio|iframe|center)\b)",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex InlineHtmlTagRegex = new(
            @"<!--[\s\S]*?-->|</?[a-zA-Z][a-zA-Z0-9:-]*(?:\s+[^<>""']*(?:""[^""]*""|'[^']*')?)*\s*/?>",
            RegexOptions.Compiled);

        private static readonly Regex LinkReferenceDefRegex = new(
            @"^ {0,3}\[(?<id>[^\[\]\r\n]+)\]:[ \t]*(?:<(?<urlAngle>[^>\s]+)>|(?<urlPlain>[^\s""'()]+))(?:[ \t]+[""'(](?<title>[^""')\r\n]*)[""')])?[ \t]*$",
            RegexOptions.Compiled);

        [ThreadStatic]
        private static Dictionary<string, (string Url, string? Title)>? _activeLinkRefs;

        public static string RenderToHtml(string markdown, bool isDarkMode = false, bool injectAssetBaseTag = false, string? documentTitle = null)
        {
            markdown ??= "";
            string normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
            string[] lines = normalized.Split('\n');

            var linkRefs = ExtractReferenceLinkDefinitions(lines);
            var prevRefs = _activeLinkRefs;
            _activeLinkRefs = linkRefs;
            var bodySb = new StringBuilder(normalized.Length * 2 + 512);
            try
            {
                RenderBlocks(lines, 0, lines.Length, lineOffset: 0, bodySb);
            }
            finally
            {
                _activeLinkRefs = prevRefs;
            }

            string baseTag = injectAssetBaseTag ? "\n  <base href=\"https://mink.assets/\" />" : "";
            string safeTitle = WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(documentTitle) ? "Markdown Preview" : documentTitle);

            string bg = isDarkMode ? "#1e1e1e" : "#ffffff";
            string fg = isDarkMode ? "#e2e8f0" : "#1f2328";
            string muted = isDarkMode ? "#94a3b8" : "#59636e";
            string border = isDarkMode ? "#383b42" : "#d0d7de";
            string codeBg = isDarkMode ? "#25262b" : "#f6f8fa";
            string inlineCodeBg = isDarkMode ? "rgba(148, 163, 184, 0.18)" : "rgba(175, 184, 193, 0.24)";
            string tableStripe = isDarkMode ? "#23252a" : "#f6f8fa";
            string linkColor = isDarkMode ? "#58a6ff" : "#0969da";
            string quoteBg = isDarkMode ? "rgba(148, 163, 184, 0.06)" : "rgba(208, 215, 222, 0.16)";
            string colorScheme = isDarkMode ? "dark" : "light";

            return $$"""
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />{{baseTag}}
  <title>{{safeTitle}}</title>
  <style>
    :root {
      color-scheme: {{colorScheme}};
    }
    * {
      box-sizing: border-box;
    }
    body {
      margin: 0;
      padding: 28px 36px 56px;
      background-color: {{bg}};
      color: {{fg}};
      font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', 'Noto Sans', Helvetica, Arial, sans-serif;
      font-size: 15px;
      line-height: 1.65;
      word-wrap: break-word;
    }
    .md-container {
      max-width: 880px;
      margin: 0 auto;
    }
    h1, h2, h3, h4, h5, h6 {
      margin-top: 24px;
      margin-bottom: 14px;
      font-weight: 600;
      line-height: 1.25;
      color: {{fg}};
    }
    h1:first-child, h2:first-child, h3:first-child {
      margin-top: 0;
    }
    h1 {
      font-size: 2em;
      padding-bottom: 0.3em;
      border-bottom: 1px solid {{border}};
    }
    h2 {
      font-size: 1.5em;
      padding-bottom: 0.3em;
      border-bottom: 1px solid {{border}};
    }
    h3 { font-size: 1.25em; }
    h4 { font-size: 1em; }
    h5 { font-size: 0.875em; }
    h6 { font-size: 0.85em; color: {{muted}}; }
    p, ul, ol, blockquote, table, pre {
      margin-top: 0;
      margin-bottom: 16px;
    }
    a {
      color: {{linkColor}};
      text-decoration: none;
    }
    a:hover {
      text-decoration: underline;
    }
    hr {
      height: 0.25em;
      padding: 0;
      margin: 24px 0;
      background-color: {{border}};
      border: 0;
      border-radius: 2px;
    }
    code {
      font-family: 'Cascadia Code', Consolas, 'SFMono-Regular', Menlo, monospace;
      font-size: 0.87em;
      padding: 0.18em 0.4em;
      border-radius: 5px;
      background-color: {{inlineCodeBg}};
    }
    pre {
      position: relative;
      padding: 14px 16px;
      overflow-x: auto;
      font-size: 0.88em;
      line-height: 1.5;
      background-color: {{codeBg}};
      border: 1px solid {{border}};
      border-radius: 6px;
    }
    pre code {
      padding: 0;
      margin: 0;
      font-size: 100%;
      background: transparent;
      border-radius: 0;
      white-space: pre;
    }
    .code-lang-tag {
      position: absolute;
      top: 6px;
      right: 10px;
      font-family: 'Segoe UI', system-ui, sans-serif;
      font-size: 10.5px;
      text-transform: uppercase;
      letter-spacing: 0.04em;
      color: {{muted}};
      user-select: none;
    }
    blockquote {
      margin-left: 0;
      margin-right: 0;
      padding: 6px 16px;
      color: {{muted}};
      background-color: {{quoteBg}};
      border-left: 4px solid {{border}};
      border-radius: 0 4px 4px 0;
    }
    blockquote > :last-child {
      margin-bottom: 0;
    }
    .md-alert {
      padding: 10px 16px;
      margin-bottom: 16px;
      border-left: 4px solid {{linkColor}};
      background-color: {{quoteBg}};
      border-radius: 0 6px 6px 0;
    }
    .md-alert-title {
      font-weight: 600;
      font-size: 13px;
      margin-bottom: 4px;
      text-transform: uppercase;
      letter-spacing: 0.03em;
    }
    .md-alert-note { border-left-color: #2f81f7; }
    .md-alert-note .md-alert-title { color: #2f81f7; }
    .md-alert-tip { border-left-color: #2ea043; }
    .md-alert-tip .md-alert-title { color: #2ea043; }
    .md-alert-important { border-left-color: #8957e5; }
    .md-alert-important .md-alert-title { color: #8957e5; }
    .md-alert-warning { border-left-color: #d29922; }
    .md-alert-warning .md-alert-title { color: #d29922; }
    .md-alert-caution { border-left-color: #f85149; }
    .md-alert-caution .md-alert-title { color: #f85149; }
    ul, ol {
      padding-left: 2em;
    }
    li + li {
      margin-top: 0.25em;
    }
    li > ul, li > ol {
      margin-top: 0.25em;
      margin-bottom: 0.25em;
    }
    li.task-list-item {
      list-style-type: none;
      margin-left: -1.4em;
    }
    input.task-check {
      margin: 0 0.5em 0.15em 0;
      vertical-align: middle;
    }
    table {
      border-collapse: collapse;
      width: 100%;
      overflow-x: auto;
      display: table;
    }
    th, td {
      padding: 7px 13px;
      border: 1px solid {{border}};
    }
    th {
      font-weight: 600;
      background-color: {{codeBg}};
    }
    tr:nth-child(2n) td {
      background-color: {{tableStripe}};
    }
    img {
      max-width: 100%;
      height: auto;
      border-radius: 4px;
    }
  </style>
</head>
<body>
  <article class="md-container">
{{Base64AssetVault.VirtualizeForPreviewHtml(bodySb.ToString())}}  </article>
</body>
</html>
""";
        }

        private static Dictionary<string, (string Url, string? Title)> ExtractReferenceLinkDefinitions(string[] lines)
        {
            var refs = new Dictionary<string, (string Url, string? Title)>(StringComparer.OrdinalIgnoreCase);
            bool inFence = false;
            char fenceChar = '\0';
            int fenceLen = 0;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (!inFence)
                {
                    var fm = FenceOpenRegex.Match(line);
                    if (fm.Success)
                    {
                        inFence = true;
                        fenceChar = fm.Groups[1].Value[0];
                        fenceLen = fm.Groups[1].Value.Length;
                        continue;
                    }

                    var dm = LinkReferenceDefRegex.Match(line);
                    if (dm.Success)
                    {
                        string id = dm.Groups["id"].Value.Trim();
                        string rawUrl = dm.Groups["urlAngle"].Success
                            ? dm.Groups["urlAngle"].Value.Trim()
                            : dm.Groups["urlPlain"].Value.Trim();
                        string? rawTitle = dm.Groups["title"].Success ? dm.Groups["title"].Value : null;
                        if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(rawUrl))
                        {
                            if (!refs.ContainsKey(id))
                            {
                                refs[id] = (WebUtility.HtmlEncode(rawUrl), rawTitle != null ? WebUtility.HtmlEncode(rawTitle) : null);
                            }
                            lines[i] = ""; // Suppress definition line while keeping 1-based line numbers intact
                        }
                    }
                }
                else
                {
                    string trimmed = line.TrimStart();
                    if (trimmed.Length >= fenceLen && IsClosingFence(trimmed, fenceChar, fenceLen))
                    {
                        inFence = false;
                    }
                }
            }

            return refs;
        }

        private static void RenderBlocks(string[] lines, int start, int end, int lineOffset, StringBuilder sb)
        {
            int i = start;
            while (i < end)
            {
                string line = lines[i];
                int sourceLine = lineOffset + i + 1;

                // 1. Blank lines
                if (string.IsNullOrWhiteSpace(line))
                {
                    i++;
                    continue;
                }

                // 2. Fenced code block (``` or ~~~)
                var fenceMatch = FenceOpenRegex.Match(line);
                if (fenceMatch.Success)
                {
                    string fenceToken = fenceMatch.Groups[1].Value;
                    char fenceChar = fenceToken[0];
                    int fenceLen = fenceToken.Length;
                    string lang = fenceMatch.Groups[2].Value.Trim();

                    var codeSb = new StringBuilder();
                    i++;
                    while (i < end)
                    {
                        string candidate = lines[i];
                        string trimmed = candidate.TrimStart();
                        if (trimmed.Length >= fenceLen && IsClosingFence(trimmed, fenceChar, fenceLen))
                        {
                            i++;
                            break;
                        }
                        if (codeSb.Length > 0) codeSb.Append('\n');
                        codeSb.Append(WebUtility.HtmlEncode(candidate));
                        i++;
                    }

                    string langAttr = string.IsNullOrEmpty(lang) ? "" : $" class=\"language-{WebUtility.HtmlEncode(lang)}\"";
                    string langBadge = string.IsNullOrEmpty(lang) ? "" : $"<span class=\"code-lang-tag\">{WebUtility.HtmlEncode(lang)}</span>";
                    sb.Append($"<pre data-source-line=\"{sourceLine}\">{langBadge}<code{langAttr}>{codeSb}</code></pre>\n");
                    continue;
                }

                // 3. ATX Heading (# .. ######)
                var atxMatch = AtxHeadingRegex.Match(line);
                if (atxMatch.Success)
                {
                    int level = atxMatch.Groups[1].Value.Length;
                    string rawHeading = atxMatch.Groups[2].Value.Trim();
                    string slug = Slugify(rawHeading);
                    sb.Append($"<h{level} id=\"{slug}\" data-source-line=\"{sourceLine}\">{RenderInlines(rawHeading)}</h{level}>\n");
                    i++;
                    continue;
                }

                // 4. Horizontal Rule (---, ***, ___)
                if (HrRegex.IsMatch(line))
                {
                    sb.Append($"<hr data-source-line=\"{sourceLine}\" />\n");
                    i++;
                    continue;
                }

                // 5. GFM Table (header row followed by delimiter row)
                if (i + 1 < end &&
                    ContainsTablePipe(line) &&
                    TryParseTableAlignments(lines[i + 1], out var alignments))
                {
                    var headerCells = SplitTableCells(line);
                    if (headerCells.Count > 0 && headerCells.Count == alignments.Count)
                    {
                        sb.Append($"<table data-source-line=\"{sourceLine}\">\n<thead>\n<tr data-source-line=\"{sourceLine}\">");
                        for (int c = 0; c < headerCells.Count; c++)
                        {
                            string alignAttr = GetAlignStyle(alignments[c]);
                            sb.Append($"<th{alignAttr}>{RenderInlines(headerCells[c])}</th>");
                        }
                        sb.Append("</tr>\n</thead>\n<tbody>\n");

                        i += 2; // Skip header + delimiter
                        while (i < end && !string.IsNullOrWhiteSpace(lines[i]) && ContainsTablePipe(lines[i]))
                        {
                            int rowLine = lineOffset + i + 1;
                            var rowCells = SplitTableCells(lines[i]);
                            sb.Append($"<tr data-source-line=\"{rowLine}\">");
                            for (int c = 0; c < alignments.Count; c++)
                            {
                                string cellText = c < rowCells.Count ? rowCells[c] : "";
                                string alignAttr = GetAlignStyle(alignments[c]);
                                sb.Append($"<td{alignAttr}>{RenderInlines(cellText)}</td>");
                            }
                            sb.Append("</tr>\n");
                            i++;
                        }

                        sb.Append("</tbody>\n</table>\n");
                        continue;
                    }
                }

                // 6. Blockquote & GitHub Alerts (> ...)
                var bqMatch = BlockquoteRegex.Match(line);
                if (bqMatch.Success)
                {
                    var innerLines = new List<string>();
                    int quoteStartLine = sourceLine;
                    while (i < end)
                    {
                        var m = BlockquoteRegex.Match(lines[i]);
                        if (!m.Success) break;
                        innerLines.Add(m.Groups[1].Value);
                        i++;
                    }

                    if (innerLines.Count > 0)
                    {
                        var alertMatch = AlertHeaderRegex.Match(innerLines[0].Trim());
                        if (alertMatch.Success)
                        {
                            string kind = alertMatch.Groups[1].Value.ToLowerInvariant();
                            string title = char.ToUpperInvariant(kind[0]) + kind.Substring(1);
                            var alertBody = new StringBuilder();
                            var remaining = innerLines.Count > 1 ? innerLines.GetRange(1, innerLines.Count - 1).ToArray() : Array.Empty<string>();
                            RenderBlocks(remaining, 0, remaining.Length, quoteStartLine, alertBody);
                            sb.Append($"<div class=\"md-alert md-alert-{kind}\" data-source-line=\"{quoteStartLine}\"><div class=\"md-alert-title\">{title}</div>{alertBody}</div>\n");
                            continue;
                        }
                    }

                    var quoteBody = new StringBuilder();
                    RenderBlocks(innerLines.ToArray(), 0, innerLines.Count, quoteStartLine - 1, quoteBody);
                    sb.Append($"<blockquote data-source-line=\"{quoteStartLine}\">\n{quoteBody}</blockquote>\n");
                    continue;
                }

                // 7. Ordered & Unordered Lists (with nested sub-lists & task items)
                var listMatch = ListItemRegex.Match(ExpandLeadingTabs(line));
                if (listMatch.Success)
                {
                    i = RenderListBlock(lines, i, end, lineOffset, sb);
                    continue;
                }

                // 8. Raw HTML block pass-through (e.g. <h1 align=center>..., <img .../>, <details>...)
                if (RawHtmlBlockStartRegex.IsMatch(line))
                {
                    sb.Append($"<div data-source-line=\"{sourceLine}\">{line}</div>\n");
                    i++;
                    continue;
                }

                // 9. Setext Heading (Heading\n==== or Heading\n----)
                if (i + 1 < end && !string.IsNullOrWhiteSpace(lines[i + 1]))
                {
                    if (SetextH1Regex.IsMatch(lines[i + 1]))
                    {
                        string text = line.Trim();
                        sb.Append($"<h1 id=\"{Slugify(text)}\" data-source-line=\"{sourceLine}\">{RenderInlines(text)}</h1>\n");
                        i += 2;
                        continue;
                    }
                    if (SetextH2Regex.IsMatch(lines[i + 1]))
                    {
                        string text = line.Trim();
                        sb.Append($"<h2 id=\"{Slugify(text)}\" data-source-line=\"{sourceLine}\">{RenderInlines(text)}</h2>\n");
                        i += 2;
                        continue;
                    }
                }

                // 10. Standard Paragraph
                var paraSb = new StringBuilder();
                int paraStartLine = sourceLine;
                while (i < end && !string.IsNullOrWhiteSpace(lines[i]))
                {
                    if (paraSb.Length > 0)
                    {
                        string cand = lines[i];
                        if (FenceOpenRegex.IsMatch(cand) ||
                            AtxHeadingRegex.IsMatch(cand) ||
                            HrRegex.IsMatch(cand) ||
                            BlockquoteRegex.IsMatch(cand) ||
                            ListItemRegex.IsMatch(ExpandLeadingTabs(cand)) ||
                            RawHtmlBlockStartRegex.IsMatch(cand))
                        {
                            break;
                        }
                        paraSb.Append('\n');
                    }
                    paraSb.Append(lines[i]);
                    i++;
                }

                string renderedPara = RenderParagraphLines(paraSb.ToString());
                sb.Append($"<p data-source-line=\"{paraStartLine}\">{renderedPara}</p>\n");
            }
        }

        private static int RenderListBlock(string[] lines, int startIdx, int end, int lineOffset, StringBuilder sb)
        {
            var items = new List<(int Indent, bool Ordered, string Text, int SourceLine)>();
            int i = startIdx;

            while (i < end)
            {
                string raw = lines[i];
                if (string.IsNullOrWhiteSpace(raw))
                {
                    // Look ahead one line to see if list continues
                    if (i + 1 < end && ListItemRegex.IsMatch(ExpandLeadingTabs(lines[i + 1])))
                    {
                        i++;
                        continue;
                    }
                    break;
                }

                string expanded = ExpandLeadingTabs(raw);
                var m = ListItemRegex.Match(expanded);
                if (m.Success)
                {
                    int indent = m.Groups[1].Value.Length;
                    string marker = m.Groups[2].Value;
                    bool ordered = char.IsDigit(marker[0]);
                    string content = m.Groups[3].Value;
                    items.Add((indent, ordered, content, lineOffset + i + 1));
                    i++;
                }
                else if (items.Count > 0 && expanded.StartsWith("  ", StringComparison.Ordinal))
                {
                    // Indented continuation line of previous list item
                    var last = items[items.Count - 1];
                    items[items.Count - 1] = (last.Indent, last.Ordered, last.Text + " " + expanded.Trim(), last.SourceLine);
                    i++;
                }
                else
                {
                    break;
                }
            }

            if (items.Count > 0)
            {
                int idx = 0;
                RenderNestedListLevel(items, ref idx, items[0].Indent, sb);
            }

            return i;
        }

        private static void RenderNestedListLevel(
            List<(int Indent, bool Ordered, string Text, int SourceLine)> items,
            ref int idx,
            int baseIndent,
            StringBuilder sb)
        {
            if (idx >= items.Count) return;

            bool isOrdered = items[idx].Ordered;
            string tag = isOrdered ? "ol" : "ul";
            sb.Append($"<{tag} data-source-line=\"{items[idx].SourceLine}\">\n");

            while (idx < items.Count)
            {
                var current = items[idx];
                if (current.Indent < baseIndent)
                {
                    break;
                }

                if (current.Indent > baseIndent)
                {
                    RenderNestedListLevel(items, ref idx, current.Indent, sb);
                    continue;
                }

                string itemText = current.Text;
                string liClass = "";
                string checkboxHtml = "";

                var taskMatch = TaskBoxRegex.Match(itemText);
                if (taskMatch.Success)
                {
                    bool isChecked = taskMatch.Groups[1].Value.Equals("x", StringComparison.OrdinalIgnoreCase);
                    itemText = taskMatch.Groups[2].Value;
                    liClass = " class=\"task-list-item\"";
                    checkboxHtml = isChecked
                        ? "<input type=\"checkbox\" class=\"task-check\" checked disabled />"
                        : "<input type=\"checkbox\" class=\"task-check\" disabled />";
                }

                sb.Append($"<li{liClass} data-source-line=\"{current.SourceLine}\">{checkboxHtml}{RenderInlines(itemText)}");
                idx++;

                if (idx < items.Count && items[idx].Indent > baseIndent)
                {
                    sb.Append('\n');
                    RenderNestedListLevel(items, ref idx, items[idx].Indent, sb);
                }

                sb.Append("</li>\n");
            }

            sb.Append($"</{tag}>\n");
        }

        private static string RenderParagraphLines(string text)
        {
            string[] lines = text.Split('\n');
            var sb = new StringBuilder();
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                bool hardBreak = line.EndsWith("  ", StringComparison.Ordinal) || line.EndsWith("\\", StringComparison.Ordinal);
                string clean = line.EndsWith("\\", StringComparison.Ordinal)
                    ? line.Substring(0, line.Length - 1)
                    : line.TrimEnd();

                sb.Append(RenderInlines(clean));
                if (i < lines.Length - 1)
                {
                    sb.Append(hardBreak ? "<br />\n" : "\n");
                }
            }
            return sb.ToString();
        }

        public static string RenderInlines(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";

            var tokens = new List<string>();
            string AddToken(string html)
            {
                string key = $"\u0001T{tokens.Count}\u0002";
                tokens.Add(html);
                return key;
            }

            // 1. Protect inline code spans (`...` or ``...``) first
            text = ProtectInlineCodeSpans(text, AddToken);

            // 2. Protect backslash-escaped characters (\*, \_, \[, \|, etc.)
            text = Regex.Replace(text, @"\\([\\`*_{}\[\]()#+\-.!|~<>])", m =>
                AddToken(WebUtility.HtmlEncode(m.Groups[1].Value)));

            // 3. Autolinks <https://...>
            text = Regex.Replace(text, @"<(https?://[^\s<>]+)>", m =>
            {
                string url = WebUtility.HtmlEncode(m.Groups[1].Value);
                return AddToken($"<a href=\"{url}\">{url}</a>");
            });

            // 4. Protect raw inline HTML tags (<img ...>, <kbd>, <br/>, <a ...>, etc.)
            text = InlineHtmlTagRegex.Replace(text, m => AddToken(m.Value));

            // 5. HTML-encode remaining literal &, <, >
            text = WebUtility.HtmlEncode(text);

            // 6. Images: ![alt](url "title")
            text = ReplaceMarkdownLinksOrImages(text, isImage: true, AddToken, tokens);

            // 7. Links: [label](url "title")
            text = ReplaceMarkdownLinksOrImages(text, isImage: false, AddToken, tokens);

            // 8. Strikethrough ~~text~~
            text = Regex.Replace(text, @"~~(.+?)~~", "<s>$1</s>");

            // 9. Bold + Italic ***text***
            text = Regex.Replace(text, @"\*\*\*(?=\S)(.+?)(?<=\S)\*\*\*", "<strong><em>$1</em></strong>");

            // 10. Bold **text** and __text__
            text = Regex.Replace(text, @"\*\*(?=\S)(.+?)(?<=\S)\*\*", "<strong>$1</strong>");
            text = Regex.Replace(text, @"(?<![a-zA-Z0-9])__(?=\S)(.+?)(?<=\S)__(?![a-zA-Z0-9])", "<strong>$1</strong>");

            // 11. Italic *text* and _text_
            text = Regex.Replace(text, @"\*(?=\S)([^*]+?)(?<=\S)\*", "<em>$1</em>");
            text = Regex.Replace(text, @"^\*([^*]+)\*$", "<em>$1</em>");
            text = Regex.Replace(text, @"(?<![a-zA-Z0-9])_(?=\S)([^_]+?)(?<=\S)_(?![a-zA-Z0-9])", "<em>$1</em>");

            // Restore protected tokens (iterating in reverse handles tokens nested inside links)
            for (int t = tokens.Count - 1; t >= 0; t--)
            {
                text = text.Replace($"\u0001T{t}\u0002", tokens[t], StringComparison.Ordinal);
            }

            return text;
        }

        private static string ProtectInlineCodeSpans(string input, Func<string, string> addToken)
        {
            int idx = input.IndexOf('`');
            if (idx < 0) return input;

            var sb = new StringBuilder(input.Length);
            int pos = 0;

            while (pos < input.Length)
            {
                int tickStart = input.IndexOf('`', pos);
                if (tickStart < 0)
                {
                    sb.Append(input, pos, input.Length - pos);
                    break;
                }

                // Check if preceded by odd number of backslashes
                if (tickStart > 0 && input[tickStart - 1] == '\\')
                {
                    sb.Append(input, pos, tickStart - pos + 1);
                    pos = tickStart + 1;
                    continue;
                }

                sb.Append(input, pos, tickStart - pos);

                int tickCount = 1;
                while (tickStart + tickCount < input.Length && input[tickStart + tickCount] == '`')
                {
                    tickCount++;
                }

                string delimiter = new string('`', tickCount);
                int searchFrom = tickStart + tickCount;
                int closeIdx = -1;

                while (searchFrom < input.Length)
                {
                    int candidate = input.IndexOf(delimiter, searchFrom, StringComparison.Ordinal);
                    if (candidate < 0) break;

                    // Must match exact backtick run length
                    bool prevIsTick = candidate > 0 && input[candidate - 1] == '`';
                    bool nextIsTick = candidate + tickCount < input.Length && input[candidate + tickCount] == '`';
                    if (!prevIsTick && !nextIsTick)
                    {
                        closeIdx = candidate;
                        break;
                    }
                    searchFrom = candidate + 1;
                }

                if (closeIdx >= 0)
                {
                    string codeContent = input.Substring(tickStart + tickCount, closeIdx - (tickStart + tickCount));
                    if (codeContent.Length >= 2 && codeContent[0] == ' ' && codeContent[codeContent.Length - 1] == ' ' && !string.IsNullOrWhiteSpace(codeContent))
                    {
                        codeContent = codeContent.Substring(1, codeContent.Length - 2);
                    }
                    sb.Append(addToken($"<code>{WebUtility.HtmlEncode(codeContent)}</code>"));
                    pos = closeIdx + tickCount;
                }
                else
                {
                    sb.Append(delimiter);
                    pos = tickStart + tickCount;
                }
            }

            return sb.ToString();
        }

        private static string ReplaceMarkdownLinksOrImages(
            string input,
            bool isImage,
            Func<string, string> addToken,
            List<string> existingTokens)
        {
            string marker = isImage ? "![" : "[";
            if (!input.Contains(marker, StringComparison.Ordinal)) return input;

            var sb = new StringBuilder(input.Length);
            int pos = 0;

            while (pos < input.Length)
            {
                int openIdx = input.IndexOf(marker, pos, StringComparison.Ordinal);
                if (openIdx < 0)
                {
                    sb.Append(input, pos, input.Length - pos);
                    break;
                }

                if (!isImage && openIdx > 0 && input[openIdx - 1] == '!')
                {
                    sb.Append(input, pos, openIdx - pos + 1);
                    pos = openIdx + 1;
                    continue;
                }

                int labelStart = openIdx + marker.Length;
                int closeBracket = FindMatchingBracket(input, labelStart);
                if (closeBracket < 0 || closeBracket + 1 >= input.Length)
                {
                    sb.Append(input, pos, labelStart - pos);
                    pos = labelStart;
                    continue;
                }

                string url;
                string? title;
                int nextPosAfterMatch;
                string label = input.Substring(labelStart, closeBracket - labelStart);

                if (input[closeBracket + 1] == '(')
                {
                    int parenStart = closeBracket + 2;
                    int closeParen = FindMatchingParen(input, parenStart);
                    if (closeParen < 0)
                    {
                        sb.Append(input, pos, labelStart - pos);
                        pos = labelStart;
                        continue;
                    }

                    string rawTarget = input.Substring(parenStart, closeParen - parenStart).Trim();
                    ParseUrlAndTitle(rawTarget, out url, out title);
                    nextPosAfterMatch = closeParen + 1;
                }
                else if (input[closeBracket + 1] == '[' && _activeLinkRefs != null && _activeLinkRefs.Count > 0)
                {
                    int refStart = closeBracket + 2;
                    int closeRefBracket = FindMatchingBracket(input, refStart);
                    if (closeRefBracket < 0)
                    {
                        sb.Append(input, pos, labelStart - pos);
                        pos = labelStart;
                        continue;
                    }

                    string rawRef = input.Substring(refStart, closeRefBracket - refStart).Trim();
                    string lookupKey = string.IsNullOrEmpty(rawRef)
                        ? StripHtmlForAlt(RestoreTokens(label, existingTokens)).Trim()
                        : WebUtility.HtmlDecode(RestoreTokens(rawRef, existingTokens)).Trim();

                    if (!_activeLinkRefs.TryGetValue(lookupKey, out var resolved))
                    {
                        sb.Append(input, pos, labelStart - pos);
                        pos = labelStart;
                        continue;
                    }

                    url = resolved.Url;
                    title = resolved.Title;
                    nextPosAfterMatch = closeRefBracket + 1;
                }
                else
                {
                    sb.Append(input, pos, labelStart - pos);
                    pos = labelStart;
                    continue;
                }

                sb.Append(input, pos, openIdx - pos);

                string titleAttr = string.IsNullOrEmpty(title) ? "" : $" title=\"{title}\"";
                if (isImage)
                {
                    string plainAlt = StripHtmlForAlt(RestoreTokens(label, existingTokens));
                    sb.Append(addToken($"<img src=\"{url}\" alt=\"{WebUtility.HtmlEncode(plainAlt)}\"{titleAttr} />"));
                }
                else
                {
                    // Allow inline formatting inside link label
                    string formattedLabel = RenderNestedLabelFormatting(label);
                    sb.Append(addToken($"<a href=\"{url}\"{titleAttr}>{formattedLabel}</a>"));
                }

                pos = nextPosAfterMatch;
            }

            return sb.ToString();
        }

        private static string RenderNestedLabelFormatting(string label)
        {
            label = Regex.Replace(label, @"\*\*(?=\S)(.+?)(?<=\S)\*\*", "<strong>$1</strong>");
            label = Regex.Replace(label, @"\*(?=\S)([^*]+?)(?<=\S)\*", "<em>$1</em>");
            return label;
        }

        private static string RestoreTokens(string text, List<string> tokens)
        {
            for (int t = tokens.Count - 1; t >= 0; t--)
            {
                text = text.Replace($"\u0001T{t}\u0002", tokens[t], StringComparison.Ordinal);
            }
            return text;
        }

        private static string StripHtmlForAlt(string s)
        {
            return Regex.Replace(WebUtility.HtmlDecode(s), "<[^>]+>", "");
        }

        private static int FindMatchingBracket(string s, int start)
        {
            int depth = 1;
            for (int i = start; i < s.Length; i++)
            {
                if (s[i] == '[') depth++;
                else if (s[i] == ']')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static int FindMatchingParen(string s, int start)
        {
            int depth = 1;
            bool inQuotes = false;
            char quoteChar = '\0';

            for (int i = start; i < s.Length; i++)
            {
                char c = s[i];
                if (inQuotes)
                {
                    if (c == quoteChar) inQuotes = false;
                    continue;
                }
                if (c is '"' or '\'')
                {
                    inQuotes = true;
                    quoteChar = c;
                }
                else if (c == '(')
                {
                    depth++;
                }
                else if (c == ')')
                {
                    depth--;
                    if (depth == 0) return i;
                }
            }
            return -1;
        }

        private static void ParseUrlAndTitle(string rawTarget, out string url, out string? title)
        {
            title = null;
            // Note: quotes are HTML-encoded as &quot; at step 5
            int quoteIdx = rawTarget.IndexOf(" &quot;", StringComparison.Ordinal);
            if (quoteIdx > 0 && rawTarget.EndsWith("&quot;", StringComparison.Ordinal))
            {
                url = rawTarget.Substring(0, quoteIdx).Trim();
                int titleStart = quoteIdx + " &quot;".Length;
                int titleLen = rawTarget.Length - titleStart - "&quot;".Length;
                if (titleLen >= 0)
                {
                    title = rawTarget.Substring(titleStart, titleLen);
                }
                return;
            }

            url = rawTarget;
        }

        private static bool IsClosingFence(string trimmedLine, char fenceChar, int minLen)
        {
            int count = 0;
            while (count < trimmedLine.Length && trimmedLine[count] == fenceChar)
            {
                count++;
            }
            if (count < minLen) return false;
            for (int i = count; i < trimmedLine.Length; i++)
            {
                if (!char.IsWhiteSpace(trimmedLine[i])) return false;
            }
            return true;
        }

        private static bool ContainsTablePipe(string line)
        {
            bool inCode = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '`') inCode = !inCode;
                else if (c == '|' && !inCode && (i == 0 || line[i - 1] != '\\'))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryParseTableAlignments(string delimiterLine, out List<string> alignments)
        {
            alignments = new List<string>();
            if (!ContainsTablePipe(delimiterLine)) return false;

            var cells = SplitTableCells(delimiterLine);
            if (cells.Count == 0) return false;

            foreach (string rawCell in cells)
            {
                string c = rawCell.Trim();
                if (!TableDelimiterCellRegex.IsMatch(c))
                {
                    alignments.Clear();
                    return false;
                }

                bool left = c.StartsWith(':');
                bool right = c.EndsWith(':');
                if (left && right) alignments.Add("center");
                else if (right) alignments.Add("right");
                else if (left) alignments.Add("left");
                else alignments.Add("");
            }

            return true;
        }

        private static List<string> SplitTableCells(string line)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith('|')) trimmed = trimmed.Substring(1);
            if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal))
            {
                trimmed = trimmed.Substring(0, trimmed.Length - 1);
            }

            var cells = new List<string>();
            var current = new StringBuilder();
            bool inCode = false;

            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (c == '`')
                {
                    inCode = !inCode;
                    current.Append(c);
                }
                else if (c == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|' && !inCode)
                {
                    current.Append('|');
                    i++;
                }
                else if (c == '|' && !inCode)
                {
                    cells.Add(current.ToString().Trim());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }

            cells.Add(current.ToString().Trim());
            return cells;
        }

        private static string GetAlignStyle(string align) => align switch
        {
            "left" => " style=\"text-align:left\"",
            "center" => " style=\"text-align:center\"",
            "right" => " style=\"text-align:right\"",
            _ => ""
        };

        private static string ExpandLeadingTabs(string line)
        {
            int i = 0;
            var sb = new StringBuilder();
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
            {
                sb.Append(line[i] == '\t' ? "    " : " ");
                i++;
            }
            sb.Append(line, i, line.Length - i);
            return sb.ToString();
        }

        private static string Slugify(string rawHeading)
        {
            string clean = Regex.Replace(rawHeading, @"<[^>]+>", "");
            clean = Regex.Replace(clean, @"[`*_~\[\]()]", "").ToLowerInvariant();
            var sb = new StringBuilder();
            bool prevDash = false;
            foreach (char c in clean)
            {
                if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                    prevDash = false;
                }
                else if ((char.IsWhiteSpace(c) || c == '-') && sb.Length > 0 && !prevDash)
                {
                    sb.Append('-');
                    prevDash = true;
                }
            }
            return sb.ToString().Trim('-');
        }
    }
}

using mink.Models;
using mink.Services;
using mink.ViewModels;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace mink.Tests
{
    public class CorePipelineTests
    {
        private readonly DiffAndPatchService _diffService = new();

        [Fact]
        public void SearchReplace_AppliesMultipleTargetedEdits_AndExtractsCleanSummary()
        {
            const string original = """
<!DOCTYPE html>
<html>
<head>
  <title>Old Title</title>
</head>
<body>
  <h1>Hello World</h1>
  <footer>Copyright 2023</footer>
</body>
</html>
""";

            const string llmOutput = """
Updated the page title and bumped the footer copyright year to 2026.

<<<<<<< SEARCH
  <title>Old Title</title>
=======
  <title>minK Web App</title>
>>>>>>> REPLACE

<<<<<<< SEARCH
  <footer>Copyright 2023</footer>
=======
  <footer>Copyright 2026</footer>
  <p class="tagline">Local First</p>
>>>>>>> REPLACE
""";

            bool applied = _diffService.TryExtractProposedContent(
                original,
                llmOutput,
                editModeEnabled: true,
                out string proposed,
                out string explanation);

            Assert.True(applied);
            Assert.Contains("<title>minK Web App</title>", proposed);
            Assert.Contains("<footer>Copyright 2026</footer>", proposed);
            Assert.Contains("<p class=\"tagline\">Local First</p>", proposed);
            Assert.DoesNotContain("<<<<<<< SEARCH", explanation);
            Assert.Contains("Updated the page title", explanation);

            var hunks = _diffService.ComputeHunks("turn1", original, proposed);
            Assert.Equal(2, hunks.Count);

            Assert.Equal(4, hunks[0].NewStartLine);
            Assert.Equal(1, hunks[0].NewLineCount);
            Assert.Single(hunks[0].OriginalLines);
            Assert.Equal("  <title>Old Title</title>", hunks[0].OriginalLines[0]);

            Assert.Equal(8, hunks[1].NewStartLine);
            Assert.Equal(2, hunks[1].NewLineCount);
            Assert.Single(hunks[1].OriginalLines);
            Assert.Equal(2, hunks[1].ModifiedLines.Length);
        }

        [Fact]
        public void SearchReplace_HandlesIndentationDriftGracefully()
        {
            const string original = "<div>\n    <span>Original</span>\n</div>";
            const string llmOutput = """
Changed span text.
<<<<<<< SEARCH
  <span>Original</span>
=======
    <span>Updated</span>
>>>>>>> REPLACE
""";

            bool applied = _diffService.TryExtractProposedContent(
                original,
                llmOutput,
                editModeEnabled: true,
                out string proposed,
                out _);

            Assert.True(applied);
            Assert.Equal("<div>\n    <span>Updated</span>\n</div>", proposed);
        }

        [Fact]
        public void SafetyGuard_PreventsTinySnippetFromClobberingLargeHtmlFile()
        {
            string largeHtml = "<!DOCTYPE html>\n<html>\n<body>\n" +
                               string.Join("\n", Enumerable.Range(1, 60).Select(i => $"  <p>Line {i}</p>")) +
                               "\n</body>\n</html>";

            const string conversationalAnswer = """
You can center elements using flexbox like this:
```css
.container {
  display: flex;
}
```
""";

            bool applied = _diffService.TryExtractProposedContent(
                largeHtml,
                conversationalAnswer,
                editModeEnabled: true,
                out string proposed,
                out _);

            Assert.False(applied);
            Assert.Equal(largeHtml, proposed);
        }

        [Fact]
        public void ComputeHunks_AccuratelyMarksPureDeletionAnchors()
        {
            const string before = "line1\nline2\nline3\nline4";
            const string after = "line1\nline4";

            var hunks = _diffService.ComputeHunks("turnDel", before, after);
            Assert.Single(hunks);
            Assert.Equal(0, hunks[0].NewLineCount);
            Assert.Equal(1, hunks[0].AnchorLine);
            Assert.Equal(new[] { "line2", "line3" }, hunks[0].OriginalLines);
        }

        [Fact]
        public async Task OllamaClient_NormalizesLanUrls_AndProbesLocalhostQwen()
        {
            Assert.Equal("http://192.168.1.150:11434", OllamaClient.NormalizeBaseUrl("192.168.1.150:11434/"));
            Assert.Equal("http://localhost:11434", OllamaClient.NormalizeBaseUrl("http://localhost:11434/"));

            var client = new OllamaClient();
            var (reachable, models, _) = await client.ProbeServerAsync("http://localhost:11434");

            if (reachable)
            {
                Assert.Contains(models, m => m.Contains("qwen2.5-coder", System.StringComparison.OrdinalIgnoreCase));
            }
        }

        [Fact]
        public void ChatTurn_RestoreAndCancelButtonVisibility_MatchesFullAndPartialCancelStates()
        {
            var turn = new ChatTurn
            {
                HasEdits = true,
                IsStreaming = false,
                TotalHunkCount = 3,
                PendingHunkCount = 3
            };

            // 1. Freshly applied turn: Keep All + Cancel visible, Restore hidden
            Assert.True(turn.CanAcceptAll);
            Assert.True(turn.CanRevertTurn);
            Assert.False(turn.CanRestoreTurn);

            // 2. Partial hunk reverted: Restore appears beside Cancel
            turn.RevertedHunkCount = 1;
            turn.PendingHunkCount = 2;
            Assert.True(turn.CanAcceptAll);
            Assert.True(turn.CanRevertTurn);
            Assert.True(turn.CanRestoreTurn);

            // 3. Remaining hunks accepted, then user manually edits/deletes lines: Restore appears beside Cancel
            turn.RevertedHunkCount = 0;
            turn.PendingHunkCount = 0;
            turn.IsPartiallyModified = true;
            Assert.False(turn.CanAcceptAll);
            Assert.True(turn.CanRevertTurn);
            Assert.True(turn.CanRestoreTurn);

            // 4. Whole turn canceled: Cancel hides and Restore appears in its place
            turn.IsPartiallyModified = false;
            turn.IsReverted = true;
            Assert.False(turn.CanAcceptAll);
            Assert.False(turn.CanRevertTurn);
            Assert.True(turn.CanRestoreTurn);

            // 5. Restored back to full turn state: Restore hides and Cancel returns
            turn.IsReverted = false;
            turn.RevertedHunkCount = 0;
            turn.IsPartiallyModified = false;
            turn.PendingHunkCount = 3;
            Assert.True(turn.CanAcceptAll);
            Assert.True(turn.CanRevertTurn);
            Assert.False(turn.CanRestoreTurn);
        }

        [Fact]
        public void SettingsService_PersistsGeneralPreferencesAndConfirmClearChatReset()
        {
            string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"mink-test-settings-{Guid.NewGuid():N}.json");
            try
            {
                var service = new SettingsService(tempSettingsPath);
                var saved = new AppSettings
                {
                    FontSize = 16,
                    TabSize = 4,
                    WordWrap = false,
                    ShowMinimap = false,
                    AutoCloseTagsAndBrackets = false,
                    DefaultLivePreview = false,
                    ShowPreviewOnStartup = false,
                    ShowAgentOnStartup = true,
                    ConfirmClearChat = false,
                    Ollama = new OllamaConfig
                    {
                        BaseUrl = "http://192.168.1.42:11434",
                        ModelName = "qwen2.5-coder:7b"
                    }
                };

                service.Save(saved);
                var reloaded = service.Load();

                Assert.Equal(16, reloaded.FontSize);
                Assert.Equal(4, reloaded.TabSize);
                Assert.False(reloaded.WordWrap);
                Assert.False(reloaded.ShowMinimap);
                Assert.False(reloaded.AutoCloseTagsAndBrackets);
                Assert.False(reloaded.DefaultLivePreview);
                Assert.False(reloaded.ShowPreviewOnStartup);
                Assert.True(reloaded.ShowAgentOnStartup);
                Assert.False(reloaded.ConfirmClearChat);
                Assert.Equal("http://192.168.1.42:11434", reloaded.Ollama.BaseUrl);

                // Resetting ConfirmClearChat in Preferences persists cleanly
                reloaded.ConfirmClearChat = true;
                service.Save(reloaded);
                Assert.True(service.Load().ConfirmClearChat);
            }
            finally
            {
                if (File.Exists(tempSettingsPath))
                {
                    File.Delete(tempSettingsPath);
                }
            }
        }

        [Fact]
        public void ResolveCliPaths_ResolvesRelativePathsSkipsFlagsAndHandlesDriveRootQuotes()
        {
            string baseDir = @"C:\Projects\DemoSite";
            string[] rawArgs = { "-n", "index.html", @"css\site.css", ".", "C:\"" };

            string[] resolved = SingleInstanceService.ResolveCliPaths(rawArgs, baseDir);

            Assert.Equal(4, resolved.Length);
            Assert.Equal(@"C:\Projects\DemoSite\index.html", resolved[0]);
            Assert.Equal(@"C:\Projects\DemoSite\css\site.css", resolved[1]);
            Assert.Equal(@"C:\Projects\DemoSite", resolved[2]);
            Assert.Equal(@"C:\", resolved[3]);
        }

        [Fact]
        public async Task SingleInstanceService_ForwardsCliFilePathsOverNamedPipe()
        {
            string testPipe = $"minK-TestPipe-{Guid.NewGuid():N}";
            var tcs = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);

            using var server = new SingleInstanceService(paths => tcs.TrySetResult(paths), testPipe);
            server.StartServer();

            // Brief delay to allow async NamedPipeServerStream listener to bind
            await Task.Delay(60);

            string[] expected = { @"C:\Work\index.html", @"C:\Work\styles.css" };
            bool forwarded = SingleInstanceService.TryForwardToRunningInstance(expected, testPipe, timeoutMs: 1000);

            Assert.True(forwarded);
            string[] received = await tcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(expected, received);
        }

        [Fact]
        public void DocumentTab_ForNewPath_DetectsWebCodeAndPlaintextAssociations()
        {
            var htmlTab = DocumentTab.ForNewPath(@"C:\Work\page.html");
            Assert.Equal("page.html", htmlTab.Title);
            Assert.Equal("html", htmlTab.Language);
            Assert.False(htmlTab.IsDirty);

            var scssTab = DocumentTab.ForNewPath(@"C:\Work\theme.scss");
            Assert.Equal("scss", scssTab.Language);

            var dockerTab = DocumentTab.ForNewPath(@"C:\Work\Dockerfile");
            Assert.Equal("dockerfile", dockerTab.Language);

            var gitCommitTab = DocumentTab.ForNewPath(@"C:\Work\.git\COMMIT_EDITMSG");
            Assert.Equal("plaintext", gitCommitTab.Language);
        }

        [Fact]
        public void HtmlSourceLocator_FindsLineById_AndClasses_AndText()
        {
            const string html = """
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <title>Test Page</title>
            </head>
            <body>
              <aside class="sidebar" id="sidebarPanel">
                <button type="button" class="btn swap-panels" id="btnSwapPanels" title="Swap Columns">
                  Swap Sides
                </button>
              </aside>
              <main class="content-panel">
                <h1 class="heading">Studio Audition Deck</h1>
                <p>Listen to takes, A/B compare against original.</p>
              </main>
            </body>
            </html>
            """;

            // 1. By ID
            var targetById = new HtmlSourceLocator.InspectTarget
            {
                TagName = "button",
                Id = "btnSwapPanels"
            };
            var match1 = HtmlSourceLocator.FindBestMatch(html, targetById);
            Assert.NotNull(match1);
            Assert.Equal(8, match1.Value.Line);

            // 2. By Class
            var targetByClass = new HtmlSourceLocator.InspectTarget
            {
                TagName = "main",
                Classes = { "content-panel" }
            };
            var match2 = HtmlSourceLocator.FindBestMatch(html, targetByClass);
            Assert.NotNull(match2);
            Assert.Equal(12, match2.Value.Line);

            // 3. By Text snippet
            var targetByText = new HtmlSourceLocator.InspectTarget
            {
                TagName = "h1",
                TextSnippet = "Studio Audition Deck"
            };
            var match3 = HtmlSourceLocator.FindBestMatch(html, targetByText);
            Assert.NotNull(match3);
            Assert.Equal(13, match3.Value.Line);

            // 4. Direct data-source-line mapping (from rendered Markdown blocks)
            var targetBySourceLine = new HtmlSourceLocator.InspectTarget
            {
                TagName = "p",
                SourceLine = 14
            };
            var match4 = HtmlSourceLocator.FindBestMatch(html, targetBySourceLine);
            Assert.NotNull(match4);
            Assert.Equal(14, match4.Value.Line);
            Assert.Equal(5, match4.Value.Column);
        }

        [Fact]
        public void MarkdownPreviewRenderer_RendersGfmBlocksInlinesThemesAndSourceLines()
        {
            const string md = """
# Welcome to minK

Use [`IWebSurface`](minK/Controls/IWebSurface.cs) with `snake_case_name` and **bold** text.

> [!NOTE]
> Offline preview supports GFM alerts.

- [x] HTML & Markdown preview
- [ ] Cloud lock-in

| Shortcut | Action |
| :--- | :---: |
| `Ctrl + S` | Save |

```python
def greet(name: str) -> str:
    return f"<hello {name}>"
```
""";

            string lightHtml = MarkdownPreviewRenderer.RenderToHtml(md, isDarkMode: false, injectAssetBaseTag: true, documentTitle: "README.md");
            Assert.Contains("background-color: #ffffff;", lightHtml);
            Assert.Contains("<base href=\"https://mink.assets/\" />", lightHtml);
            Assert.Contains("<h1 id=\"welcome-to-mink\" data-source-line=\"1\">Welcome to minK</h1>", lightHtml);
            Assert.Contains("<a href=\"minK/Controls/IWebSurface.cs\"><code>IWebSurface</code></a>", lightHtml);
            Assert.Contains("snake_case_name", lightHtml);
            Assert.DoesNotContain("<em>case</em>", lightHtml);
            Assert.Contains("md-alert-note", lightHtml);
            Assert.Contains("type=\"checkbox\" class=\"task-check\" checked disabled", lightHtml);
            Assert.Contains("<table data-source-line=\"11\">", lightHtml);
            Assert.Contains("&lt;hello {name}&gt;", lightHtml);

            string darkHtml = MarkdownPreviewRenderer.RenderToHtml(md, isDarkMode: true);
            Assert.Contains("background-color: #1e1e1e;", darkHtml);
            Assert.Contains("color-scheme: dark;", darkHtml);
        }

        [Fact]
        public void PreviewVisibilityAndBase64State_AutoHidesNonPreviewableTabs_AndTracksBase64Blobs()
        {
            var vm = new MainViewModel();

            // Default preview background mode is browser-accurate plain white (dark mode off)
            Assert.False(vm.IsPreviewDarkMode);
            Assert.Equal(Avalonia.Media.Brushes.White, vm.PreviewCanvasBackground);
            Assert.True(vm.CanPreviewActiveWorkspace);

            // Opening a Markdown tab keeps preview active and targets the Markdown tab
            var mdTab = DocumentTab.ForNewPath(@"C:\Work\README.md");
            mdTab.Content = "# Hello Markdown";
            vm.Tabs.Add(mdTab);
            vm.ActiveTab = mdTab;
            Assert.True(vm.CanPreviewActiveWorkspace);
            Assert.True(vm.IsPreviewVisible);
            Assert.Equal("README.md", vm.PreviewTargetTitle);

            // Switching to a Python tab automatically hides the preview pane
            var pyTab = DocumentTab.ForNewPath(@"C:\Work\app.py");
            pyTab.Content = "print('hello')";
            vm.Tabs.Add(pyTab);
            vm.ActiveTab = pyTab;
            Assert.False(vm.CanPreviewActiveWorkspace);
            Assert.False(vm.IsPreviewVisible);

            // Switching back to Markdown automatically restores the preview pane
            vm.ActiveTab = mdTab;
            Assert.True(vm.CanPreviewActiveWorkspace);
            Assert.True(vm.IsPreviewVisible);

            // Base64 detection & dynamic toolbar collapse/expand button state
            const string htmlWithBlobs = """
            <img src="data:image/webp;base64,UklGRkAAAABXRUJQVlA4WAoAAAAQAAAADwAABwAA" />
            <img src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAUA" />
            """;
            Assert.Equal(2, DocumentTab.CountBase64Embeds(htmlWithBlobs));

            var b64Tab = DocumentTab.ForNewPath(@"C:\Work\embed.html");
            b64Tab.Content = htmlWithBlobs;
            b64Tab.Base64BlobCount = DocumentTab.CountBase64Embeds(htmlWithBlobs);
            b64Tab.Base64CollapsedCount = 0;
            vm.Tabs.Add(b64Tab);
            vm.ActiveTab = b64Tab;

            Assert.True(vm.ActiveTabHasBase64);
            Assert.False(vm.ActiveTabAllBase64Collapsed);
            Assert.Equal("▸ Collapse Base64 (2)", vm.Base64ToggleButtonText);

            b64Tab.Base64CollapsedCount = 2;
            Assert.True(vm.ActiveTabAllBase64Collapsed);
            Assert.Equal("▾ Expand Base64 (2)", vm.Base64ToggleButtonText);
        }

        [Fact]
        public void UpdateService_ComparesVersions_ParsesGitHubReleaseJson_AndExtractsSha256()
        {
            Assert.Equal("1.2.0", UpdateService.CurrentVersion);
            Assert.True(UpdateService.IsVersionNewer("v1.2.1", "1.2.0"));
            Assert.True(UpdateService.IsVersionNewer("v1.3", "1.2.0"));
            Assert.False(UpdateService.IsVersionNewer("v1.2.0", "1.2.0"));
            Assert.False(UpdateService.IsVersionNewer("v1.1.2", "1.2.0"));
            Assert.False(UpdateService.IsVersionNewer("v1.2.0-rc1", "1.2.0"));

            const string releaseJson = """
            {
              "tag_name": "v1.2.0",
              "name": "minK v1.2.0",
              "body": "Added Scoped Team Pipeline, Thermal Guard, and minK COAT companion.",
              "html_url": "https://github.com/blainekyle/minK/releases/tag/v1.2.0",
              "assets": [
                {
                  "name": "minK-COAT-Setup-1.2.0-win-x64.exe",
                  "size": 31800000,
                  "browser_download_url": "https://github.com/blainekyle/minK/releases/download/v1.2.0/minK-COAT-Setup-1.2.0-win-x64.exe"
                },
                {
                  "name": "minK-Setup-1.2.0-win-x64.exe",
                  "size": 34700000,
                  "browser_download_url": "https://github.com/blainekyle/minK/releases/download/v1.2.0/minK-Setup-1.2.0-win-x64.exe"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "size": 95,
                  "browser_download_url": "https://github.com/blainekyle/minK/releases/download/v1.2.0/SHA256SUMS.txt"
                }
              ]
            }
            """;

            var parsed = UpdateService.ParseGitHubReleaseJson(releaseJson, "1.1.1");
            Assert.True(parsed.ReachedServer);
            Assert.True(parsed.IsUpdateAvailable);
            Assert.Equal("1.2.0", parsed.LatestVersion);
            Assert.NotNull(parsed.Release);
            Assert.Equal("minK-Setup-1.2.0-win-x64.exe", parsed.Release.InstallerFileName);
            Assert.Equal("https://github.com/blainekyle/minK/releases/download/v1.2.0/minK-Setup-1.2.0-win-x64.exe", parsed.Release.InstallerDownloadUrl);
            Assert.Equal("https://github.com/blainekyle/minK/releases/download/v1.2.0/SHA256SUMS.txt", parsed.Release.Sha256SumsUrl);

            const string sums = "6dcd6552838d62f8620045860ef810bc4bf2804bdeb8e0a662458bf287767c8a  minK-Setup-1.2.0-win-x64.exe\n";
            Assert.Equal(
                "6dcd6552838d62f8620045860ef810bc4bf2804bdeb8e0a662458bf287767c8a",
                UpdateService.ExtractSha256ForFile(sums, "minK-Setup-1.2.0-win-x64.exe"));
        }

        [Fact]
        public void UpdateService_StartupAndPeriodicTimers_DefaultOff_AndRespect30_60_120DayCooldowns()
        {
            var settings = new AppSettings();
            var t0 = new DateTimeOffset(2026, 12, 8, 16, 0, 0, TimeSpan.Zero);

            // 1. Off by default
            Assert.False(settings.CheckForUpdatesOnLaunch);
            Assert.False(settings.PeriodicUpdateCheckEnabled);
            Assert.False(UpdateService.IsStartupCheckDue(settings, t0));

            // 2. Every-launch check mode
            settings.CheckForUpdatesOnLaunch = true;
            Assert.True(UpdateService.IsStartupCheckDue(settings, t0));

            // 3. Periodic Update Check mode (30 / 60 / 120 days)
            foreach (int interval in new[] { 30, 60, 120 })
            {
                var s = new AppSettings
                {
                    PeriodicUpdateCheckEnabled = true,
                    PeriodicUpdateIntervalDays = interval
                };

                // First launch with periodic enabled: due immediately
                Assert.True(UpdateService.IsStartupCheckDue(s, t0));

                // Complete check -> writes internal timer for +interval days
                UpdateService.RecordCompletedCheck(s, t0);
                Assert.NotNull(s.NextScheduledUpdateCheckUtc);
                Assert.Equal(t0.AddDays(interval), s.NextScheduledUpdateCheckUtc.Value);

                // Before cooldown expires -> skipped
                Assert.False(UpdateService.IsStartupCheckDue(s, t0.AddDays(interval - 1)));

                // Once cooldown expires -> due again
                Assert.True(UpdateService.IsStartupCheckDue(s, t0.AddDays(interval)));
            }
        }

        private sealed class RecordingWebSurface : mink.Controls.IWebSurface
        {
            public bool IsReady => true;
            public event EventHandler? SurfaceReady;
            public event EventHandler<string>? WebMessageReceived;
            public string? LastNavigatedUrl { get; private set; }
            public string? LastNavigatedHtml { get; private set; }
            public System.Collections.Generic.List<(string Json, int ThreadId)> PostedMessages { get; } = new();

            public void MapLocalFolder(string virtualHostName, string folderPath) { }
            public Task NavigateAsync(string url) { LastNavigatedUrl = url; return Task.CompletedTask; }
            public Task NavigateToStringAsync(string htmlContent) { LastNavigatedHtml = htmlContent; return Task.CompletedTask; }
            public Task PostJsonMessageAsync(string jsonPayload)
            {
                PostedMessages.Add((jsonPayload, System.Threading.Thread.CurrentThread.ManagedThreadId));
                return Task.CompletedTask;
            }
            public Task<string?> ExecuteScriptAsync(string javascript) => Task.FromResult<string?>(null);
            public Task ReloadAsync() => Task.CompletedTask;
            public void SetDefaultBackgroundColor(bool darkCanvas) { }
            public void Focus() { }
            public void EmitReady() => SurfaceReady?.Invoke(this, EventArgs.Empty);
            public void EmitWebMessage(string json) => WebMessageReceived?.Invoke(this, json);
        }

        [Fact]
        public void ToggleAllBase64Command_PostsOnCallerThreadWithoutSyncContext_AndHandlesMultilineEmbeds()
        {
            const string multilineBlobs = """
            <img src="data:image/webp;base64,UklGRkAAAABXRUJQVlA4WAoAAAAQAAAADwAABwAA" />
            <img src="data:image/png; charset=utf-8; base64,
              iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==
            " />
            """;
            Assert.Equal(2, DocumentTab.CountBase64Embeds(multilineBlobs));

            var prevCtx = System.Threading.SynchronizationContext.Current;
            try
            {
                // Simulate Win32 WndProc mouse click where SynchronizationContext.Current is null
                System.Threading.SynchronizationContext.SetSynchronizationContext(null);
                int callerThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;

                var vm = new MainViewModel();
                var fakeSurface = new RecordingWebSurface();
                vm.AttachEditorSurface(fakeSurface);

                Assert.Equal($"https://mink.editor/index.html?v={UpdateService.CurrentVersion}", fakeSurface.LastNavigatedUrl);

                var tab = DocumentTab.ForNewPath(@"C:\Work\hero.html");
                tab.Content = multilineBlobs;
                tab.Base64BlobCount = DocumentTab.CountBase64Embeds(multilineBlobs);
                tab.Base64CollapsedCount = 0;
                vm.Tabs.Add(tab);
                vm.ActiveTab = tab;

                fakeSurface.PostedMessages.Clear();
                vm.ToggleAllBase64Command.Execute(null);

                Assert.Single(fakeSurface.PostedMessages);
                Assert.Equal(callerThreadId, fakeSurface.PostedMessages[0].ThreadId);
                Assert.Contains("\"type\":\"toggleAllBase64\"", fakeSurface.PostedMessages[0].Json);
                Assert.Contains($"\"tabId\":\"{tab.Id}\"", fakeSurface.PostedMessages[0].Json);
                Assert.Contains("\"collapse\":true", fakeSurface.PostedMessages[0].Json);

                tab.Base64CollapsedCount = 2;
                fakeSurface.PostedMessages.Clear();
                vm.ToggleAllBase64Command.Execute(null);

                Assert.Single(fakeSurface.PostedMessages);
                Assert.Equal(callerThreadId, fakeSurface.PostedMessages[0].ThreadId);
                Assert.Contains("\"collapse\":false", fakeSurface.PostedMessages[0].Json);
            }
            finally
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(prevCtx);
            }
        }

        [Fact]
        public void DocumentStructureService_ComputesHtmlDomCensus_MasksBase64_AndChunksCodeLanguages()
        {
            var svc = new DocumentStructureService();
            string b64 = "UklGR" + new string('A', 200) + "==";
            string html = $$"""
            <!DOCTYPE html>
            <html lang="en">
            <head>
              <meta charset="UTF-8" />
              <title>Audition Deck</title>
              <link rel="stylesheet" href="theme.css" />
              <style>
                :root { --bg: #111; }
                .sidebar { width: 260px; }
                .deck { flex: 1; }
              </style>
            </head>
            <body>
              <aside id="sidebarPanel" class="sidebar">
                <img src="data:image/webp;base64,{{b64}}" alt="logo" />
                <button id="btnSwap">Swap</button>
              </aside>
              <main id="mainDeck" class="deck">
                <h1>Studio Audition Deck</h1>
                <p>Compare stems cleanly.</p>
              </main>
            </body>
            <script>
              console.log('trailing outside-body script');
            </script>
            </html>
            """;

            var map = svc.Analyze(html, "html", "index.html");
            Assert.NotNull(map.HtmlCensus);
            Assert.True(map.HtmlCensus!.HasHead);
            Assert.Equal(3, map.HtmlCensus.HeadNonStyleItemCount); // meta, title, link
            Assert.True(map.HtmlCensus.HasStyle);
            Assert.Equal(1, map.HtmlCensus.StyleBlockCount);
            Assert.True(map.HtmlCensus.StyleTotalCharCount > 50);
            Assert.True(map.HtmlCensus.HasBody);
            Assert.Equal(2, map.HtmlCensus.BodyTopLevelChildCount);
            Assert.Equal(1, map.HtmlCensus.StrayOutsideBodyCount); // trailing <script>
            Assert.Equal(1, map.HtmlCensus.EmbeddedBase64BlobCount);
            Assert.True(map.HtmlCensus.RemainingStructuralEssentialsCharCount > 30);

            var body1 = map.FindChunk("body-1");
            var body2 = map.FindChunk("body-2");
            var styleChunk = map.FindChunk("head-style");
            var outside1 = map.FindChunk("outside-1");
            Assert.NotNull(body1);
            Assert.NotNull(body2);
            Assert.NotNull(styleChunk);
            Assert.NotNull(outside1);

            // Mask & unmask Base64 inside body-1
            string slice1 = map.ExtractSlice(body1!);
            var (masked, vault) = DocumentStructureService.MaskBase64Payloads(slice1);
            Assert.Single(vault);
            Assert.DoesNotContain(b64, masked);
            Assert.Equal(slice1, DocumentStructureService.UnmaskBase64Payloads(masked, vault));

            // Python & Markdown structural chunking
            const string py = """
            import os

            def load_data(path: str):
                return open(path).read()

            class Processor:
                def run(self):
                    return 42
            """;
            var pyMap = svc.Analyze(py, "python", "tool.py");
            Assert.NotEmpty(pyMap.Chunks);

            const string md = "# Intro\nHello\n\n## Architecture\nDetails\n";
            var mdMap = svc.Analyze(md, "markdown", "README.md");
            Assert.NotEmpty(mdMap.Chunks);
        }

        private sealed class FakeSequentialOllamaHandler : System.Net.Http.HttpMessageHandler
        {
            private readonly Queue<string> _responses = new();
            public List<string> CapturedBodies { get; } = new();

            public void EnqueueGenerateResponse(string text) => _responses.Enqueue(text);

            protected override async Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request,
                System.Threading.CancellationToken cancellationToken)
            {
                string body = request.Content != null
                    ? await request.Content.ReadAsStringAsync(cancellationToken)
                    : "";
                CapturedBodies.Add(body);

                if (request.RequestUri?.AbsolutePath.EndsWith("/api/show", StringComparison.OrdinalIgnoreCase) == true)
                {
                    const string showJson = """{"details":{"parameter_size":"3.1B","quantization_level":"Q4_K_M"}}""";
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.StringContent(showJson, System.Text.Encoding.UTF8, "application/json")
                    };
                }

                string next = _responses.Count > 0 ? _responses.Dequeue() : "{}";
                string ndjsonLine = System.Text.Json.JsonSerializer.Serialize(new { response = next, done = true }) + "\n";
                return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(ndjsonLine, System.Text.Encoding.UTF8, "application/x-ndjson")
                };
            }
        }

        private sealed class NoOpTeamUiCallbacks : IScopedTeamUiCallbacks
        {
            public List<string> StepTitles { get; } = new();
            public void SetPipelineHeader(string header) { }
            public string AddStep(string title, string detail, TeamStepState initialState = TeamStepState.Pending)
            {
                StepTitles.Add(title);
                return Guid.NewGuid().ToString("N");
            }
            public void UpdateStep(string stepId, TeamStepState state, string? detail = null, string? newTitle = null) { }
            public void SetAssistantProgress(string statusText, bool markServerOnline = true) { }
            public void SetInterTurnGateStatus(string bannerText, bool isPaused, bool isThermalCooling) { }
        }

        [Fact]
        public async Task ScopedTeamAgentService_ExecutesOrchestratorPlan_SandboxedWorker_UserNote_AndPass2FollowUp()
        {
            Assert.Equal(1.5, OllamaClient.TryParseParameterBillionsFromString("qwen2.5-coder:1.5b"));
            Assert.Equal(7.0, OllamaClient.TryParseParameterBillionsFromString("qwen2.5-coder:7b-instruct-q5_K_M"));
            Assert.Equal(0.5, OllamaClient.TryParseParameterBillionsFromString("500M"));

            var handler = new FakeSequentialOllamaHandler();
            var httpClient = new System.Net.Http.HttpClient(handler);
            var ollama = new OllamaClient(httpClient);
            var structSvc = new DocumentStructureService();
            var diffSvc = new DiffAndPatchService();
            using var thermalSvc = new ThermalMonitorService();
            var teamSvc = new ScopedTeamAgentService(ollama, structSvc, diffSvc, thermalSvc);

            string html = """
            <!DOCTYPE html>
            <html>
            <head>
              <title>Test</title>
              <style>
                .deck { padding: 16px; }
              </style>
            </head>
            <body>
              <aside id="nav">Untouched Sidebar</aside>
              <main class="deck">
                <h1>Old Heading</h1>
              </main>
            </body>
            </html>
            """;

            var profile = await ollama.GetModelProfileAsync("http://localhost:11434", "qwen2.5-coder:3b");
            Assert.True(profile.IsSmallModel);

            var map = structSvc.Analyze(html, "html", "index.html");
            Assert.True(ScopedTeamAgentService.ShouldEngageTeamPipeline("team", true, profile, map));

            // 1. Orchestrator Plan: assigns ONLY body-2 (<main class="deck">), leaving body-1 (<aside>) locked
            handler.EnqueueGenerateResponse("""
            {
              "planSummary": "Update heading in main deck.",
              "needsCodeEdits": true,
              "directAnswer": "",
              "jobs": [
                { "chunkId": "body-2", "role": "Deck Markup Worker", "instruction": "Rename heading to Live Deck and add .badge-live span" }
              ]
            }
            """);

            // 2. Pass 1 Worker (body-2): updates heading and raises a cross-chunk concern for <style>
            handler.EnqueueGenerateResponse("""
            Updated main deck heading and added live badge.
            <<<<<<< SEARCH
                <h1>Old Heading</h1>
            =======
                <h1>Live Deck <span class="badge-live">ON</span></h1>
            >>>>>>> REPLACE
            NOTES_FOR_ORCHESTRATOR:
            - Added `.badge-live` in body-2; `head-style` needs a `.badge-live` CSS rule.
            """);

            // 3. Orchestrator Review: sees worker concern + injected user note, schedules Pass 2 on `head-style`
            handler.EnqueueGenerateResponse("""
            {
              "reviewSummary": "Updated main deck and scheduled Pass 2 stylesheet rule for .badge-live.",
              "runSecondPass": true,
              "secondPassJobs": [
                { "chunkId": "head-style", "role": "CSS Follow-Up Worker", "instruction": "Add .badge-live color rule" }
              ]
            }
            """);

            // 4. Pass 2 Worker (head-style): adds .badge-live CSS rule
            handler.EnqueueGenerateResponse("""
            Added .badge-live style rule.
            <<<<<<< SEARCH
                .deck { padding: 16px; }
            =======
                .deck { padding: 16px; }
                .badge-live { color: #3fb950; }
            >>>>>>> REPLACE
            NOTES_FOR_ORCHESTRATOR:
            None
            """);

            var gate = new TeamPipelineControlGate();
            gate.InjectUserNote("Please ensure .badge-live uses green #3fb950.");
            var ui = new NoOpTeamUiCallbacks();
            var settings = new AppSettings { AgentPipelineMode = "team" };

            var result = await teamSvc.RunPipelineAsync(
                settings, profile, "index.html", "html", map,
                "Update the deck heading to Live Deck with an ON badge",
                gate, ui, System.Threading.CancellationToken.None);

            Assert.True(result.HasCodeEdits);
            Assert.Contains("<aside id=\"nav\">Untouched Sidebar</aside>", result.ProposedFullContent);
            Assert.Contains("<h1>Live Deck <span class=\"badge-live\">ON</span></h1>", result.ProposedFullContent);
            Assert.Contains(".badge-live { color: #3fb950; }", result.ProposedFullContent);
            Assert.Equal(5, handler.CapturedBodies.Count); // 1 /api/show + 4 sequential turns
        }

        [Fact]
        public void CoatHardwareAndCatalogAdvisor_ScoresGpuProfiles_AndMergesSettingsLosslessly()
        {
            var hostProfile = mink.Coat.Services.HardwareProfilerService.ScanDevice();
            Assert.True(hostProfile.LogicalCores >= 1);
            Assert.True(hostProfile.TotalSystemRamGb > 0.5);

            var gpu12Gb = new mink.Coat.Services.HardwareProfile
            {
                CpuName = "Ryzen 7",
                LogicalCores = 16,
                HasAvx2 = true,
                TotalSystemRamGb = 32,
                AvailableSystemRamGb = 24,
                PrimaryGpu = new mink.Coat.Services.GpuAdapterInfo("RTX 4070", "NVIDIA", 12.0, 16.0, IsDiscrete: true),
                ComputeKind = mink.Coat.Services.ComputeTierKind.DiscreteGpu,
                EffectiveAcceleratorBudgetGb = 11.0,
                FreeDiskGb = 120
            };

            var ranked = mink.Coat.Services.ModelCatalogService.EvaluateForHardware(gpu12Gb);
            Assert.NotEmpty(ranked);
            Assert.Contains(ranked, r => r.IsTopRecommendation);
            var q7b = ranked.First(r => r.Spec.Tag == "qwen2.5-coder:7b");
            Assert.Contains("4.7 GB download", q7b.InstalledPillText);
            Assert.Contains("12.0 GB VRAM", q7b.DeviceFitExplanation);
            var q32b = ranked.First(r => r.Spec.Tag == "qwen2.5-coder:32b");
            Assert.Equal(mink.Coat.Services.HardwareFitLevel.HeavyOffloadSlow, q32b.FitLevel);

            var laptop4Gb = new mink.Coat.Services.HardwareProfile
            {
                CpuName = "Core Ultra 5",
                LogicalCores = 12,
                HasAvx2 = true,
                TotalSystemRamGb = 16,
                AvailableSystemRamGb = 9,
                ComputeKind = mink.Coat.Services.ComputeTierKind.UnifiedApuOrIntegratedGpu,
                EffectiveAcceleratorBudgetGb = 6.5,
                FreeDiskGb = 80
            };
            var laptopRanked = mink.Coat.Services.ModelCatalogService.EvaluateForHardware(laptop4Gb);
            var topLaptop = laptopRanked.First(r => r.IsTopRecommendation);
            Assert.True(topLaptop.Spec.ParameterBillions <= 7.0);
        }

        [Fact]
        public async Task ChatSnippetManifestService_LinksMultiSnippetChatTurns_AndResolvesVirtualAliasesInPreview()
        {
            string tempSnippetsDir = Path.Combine(Path.GetTempPath(), $"mink-snippets-test-{Guid.NewGuid():N}");
            try
            {
                // Session 1 Turn 1: HTML referencing theme.css + script.js, unnamed CSS block, and Markdown-labeled JS block
                var turn1Blocks = new[]
                {
                    new RawChatCodeBlock
                    {
                        Index = 0,
                        Language = "html",
                        PrecedingContext = "### HTML Page\n",
                        Code = """
                        <!DOCTYPE html>
                        <html>
                        <head>
                          <link rel="stylesheet" href="theme.css" />
                        </head>
                        <body>
                          <canvas id="canvas"></canvas>
                          <script src="script.js"></script>
                        </body>
                        </html>
                        """
                    },
                    new RawChatCodeBlock
                    {
                        Index = 1,
                        Language = "css",
                        PrecedingContext = "And here is the stylesheet:\n",
                        Code = "body { background: #050505; }"
                    },
                    new RawChatCodeBlock
                    {
                        Index = 2,
                        Language = "javascript",
                        PrecedingContext = "\n### JavaScript (script.js)\n",
                        Code = "const meshColor = 'cyan'; drawFresnelMesh(meshColor);"
                    }
                };

                string htmlPath = ChatSnippetManifestService.StageMessageSnippets(
                    "session-alpha",
                    "session-alpha-m1",
                    clickedBlockIndex: 0,
                    turn1Blocks,
                    tempSnippetsDir);

                Assert.True(File.Exists(htmlPath));
                Assert.True(File.Exists(ChatSnippetManifestService.GetManifestPath(tempSnippetsDir)));

                var companions = ChatSnippetManifestService.GetLinkedCompanionsForHtml(htmlPath);
                Assert.Equal(2, companions.Count);

                var cssComp = companions.First(c => c.NormalizedLanguage == "css");
                var jsComp = companions.First(c => c.NormalizedLanguage == "javascript");
                Assert.Contains("theme.css", cssComp.VirtualAliases);
                Assert.Contains("script.js", jsComp.VirtualAliases);
                Assert.Equal(htmlPath, ChatSnippetManifestService.TryGetLinkedHostHtmlPath(jsComp.DiskFullPath));

                // Separate Session 2 also using "script.js" must NEVER collide with Session 1
                string session2HtmlPath = ChatSnippetManifestService.StageMessageSnippets(
                    "session-beta",
                    "session-beta-m1",
                    clickedBlockIndex: 0,
                    new[]
                    {
                        new RawChatCodeBlock
                        {
                            Index = 0,
                            Language = "html",
                            Code = "<!DOCTYPE html><html><body><script src=\"script.js\"></script></body></html>"
                        },
                        new RawChatCodeBlock
                        {
                            Index = 1,
                            Language = "javascript",
                            PrecedingContext = "### JavaScript (script.js)",
                            Code = "console.log('BETA_SESSION_ONLY');"
                        }
                    },
                    tempSnippetsDir);

                var isolatedSettings = new SettingsService(Path.Combine(tempSnippetsDir, "isolated-settings.json"));

                // 1. Opening ONLY the HTML snippet in minK resolves both unopened CSS and JS companions from disk
                var vm = new MainViewModel(isolatedSettings);
                var fakePreview = new RecordingWebSurface();
                vm.AttachDockedPreviewSurface(fakePreview);
                vm.OpenFileFromPath(htmlPath);
                await vm.RefreshPreviewImmediateAsync();

                Assert.NotNull(fakePreview.LastNavigatedHtml);
                Assert.Contains("body { background: #050505; }", fakePreview.LastNavigatedHtml);
                Assert.Contains("const meshColor = 'cyan';", fakePreview.LastNavigatedHtml);
                Assert.DoesNotContain("BETA_SESSION_ONLY", fakePreview.LastNavigatedHtml);

                // 2. Opening the JS snippet in a second tab and editing it updates Live Preview with live in-memory edits
                vm.OpenFileFromPath(jsComp.DiskFullPath);
                Assert.Equal(Path.GetFileName(htmlPath), vm.PreviewTargetTitle);
                vm.ActiveTab!.Content = "const meshColor = 'violet'; drawFresnelMesh(meshColor);";
                await vm.RefreshPreviewImmediateAsync();

                Assert.Contains("const meshColor = 'violet';", fakePreview.LastNavigatedHtml);

                // 3. Opening ONLY the JS snippet first in a fresh minK instance auto-loads its linked HTML host tab for preview
                var vmJsFirst = new MainViewModel(isolatedSettings);
                var fakePreview2 = new RecordingWebSurface();
                vmJsFirst.AttachDockedPreviewSurface(fakePreview2);
                vmJsFirst.OpenFileFromPath(jsComp.DiskFullPath);
                await vmJsFirst.RefreshPreviewImmediateAsync();

                Assert.Equal(Path.GetFileName(jsComp.DiskFullPath), vmJsFirst.ActiveTab!.Title);
                Assert.Equal(Path.GetFileName(htmlPath), vmJsFirst.PreviewTargetTitle);
                Assert.Contains("drawFresnelMesh", fakePreview2.LastNavigatedHtml);

                // 4. Follow-up turn in Session 1 with only an updated JS snippet automatically links and overrides script.js
                ChatSnippetManifestService.StageMessageSnippets(
                    "session-alpha",
                    "session-alpha-m3",
                    clickedBlockIndex: 0,
                    new[]
                    {
                        new RawChatCodeBlock
                        {
                            Index = 0,
                            Language = "javascript",
                            PrecedingContext = "Updated `script.js`:",
                            Code = "const meshColor = 'emerald-v2'; drawFresnelMesh(meshColor);"
                        }
                    },
                    tempSnippetsDir);

                var vmFollowUp = new MainViewModel(isolatedSettings);
                var fakePreview3 = new RecordingWebSurface();
                vmFollowUp.AttachDockedPreviewSurface(fakePreview3);
                vmFollowUp.OpenFileFromPath(htmlPath);
                await vmFollowUp.RefreshPreviewImmediateAsync();

                Assert.Contains("emerald-v2", fakePreview3.LastNavigatedHtml);
                Assert.DoesNotContain("BETA_SESSION_ONLY", fakePreview3.LastNavigatedHtml);
            }
            finally
            {
                if (Directory.Exists(tempSnippetsDir))
                {
                    Directory.Delete(tempSnippetsDir, recursive: true);
                }
            }
        }

        [Fact]
        public void RecentMenu_SmartNewFileRanking_AndGpuHotspotFlameIndicator_WorkEndToEnd()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"mink-ui-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsSvc = new SettingsService(Path.Combine(tempDir, "settings.json"));
                var vm = new MainViewModel(settingsSvc);

                // 1. Default +New ordering starts with HTML at #1
                var initialOrder = vm.GetOrderedNewFileTypes();
                Assert.Equal("html", initialOrder[0].TypeKey);
                Assert.True(initialOrder.Count >= 30);

                // 2. Creating Python and WGSL tabs updates usage frequency and floats most-used types to the top
                vm.CreateNewTabOfTypeCommand.Execute("python");
                Assert.Equal("untitled-1.py", vm.ActiveTab!.Title);
                Assert.Equal("python", vm.ActiveTab.Language);
                Assert.False(vm.IsPreviewVisible); // Non-previewable Python tab auto-hides preview

                vm.CreateNewTabOfTypeCommand.Execute("python");
                vm.CreateNewTabOfTypeCommand.Execute("wgsl");
                Assert.Equal("untitled-3.wgsl", vm.ActiveTab.Title);

                var rankedOrder = vm.GetOrderedNewFileTypes();
                Assert.Equal("python", rankedOrder[0].TypeKey);
                Assert.Equal(2, rankedOrder[0].UsageCount);
                Assert.Equal("wgsl", rankedOrder[1].TypeKey);
                Assert.Equal(1, rankedOrder[1].UsageCount);

                // Ctrl+N (NewFileCommand) now defaults to the user's #1 top-used filetype (Python)
                vm.NewFileCommand.Execute(null);
                Assert.EndsWith(".py", vm.ActiveTab.Title);

                // 3. Recent... menu tracks opened files in MRU order, deduplicates, and ignores deleted files
                string fileA = Path.Combine(tempDir, "app.py");
                string fileB = Path.Combine(tempDir, "notes.md");
                File.WriteAllText(fileA, "print('ok')");
                File.WriteAllText(fileB, "# Notes");

                var vm2 = new MainViewModel(settingsSvc);
                vm2.OpenFileFromPath(fileA);
                vm2.OpenFileFromPath(fileB);
                vm2.OpenFileFromPath(fileA); // Re-opening promotes fileA back to index 0

                var recents = vm2.GetRecentFileEntries();
                Assert.Equal(2, recents.Count);
                Assert.Equal("app.py", recents[0].FileName);
                Assert.Equal("notes.md", recents[1].FileName);

                File.Delete(fileB);
                Assert.Single(vm2.GetRecentFileEntries());

                vm2.ClearRecentFilesCommand.Execute(null);
                Assert.Empty(vm2.GetRecentFileEntries());

                // 4. Live GPU Hotspot + Color-Coded Flame Indicator (Gray=Cool, Yellow=Warm, Red=Hot)
                Assert.False(vm2.HasGpuTempReading);
                Assert.Equal("", vm2.GpuTempBadgeText);
                Assert.Equal(ThermalHeatLevel.Cool, vm2.CurrentThermalHeatLevel);

                // Cool GPU Hotspot (54.2°C Hotspot, 45.0°C Core) -> prefers Hotspot ("54°C") and renders Gray flame
                vm2.ApplyThermalSnapshot(new ThermalSnapshot(
                    true, "HWiNFO", GpuTempCelsius: 45.0, CpuTempCelsius: 42.0, GpuPowerWatts: 18.0,
                    IsOnBatteryPower: false, BatteryPercent: null, DiagnosticHint: null, GpuHotspotCelsius: 54.2));
                Assert.True(vm2.HasGpuTempReading);
                Assert.Equal("54°C", vm2.GpuTempBadgeText);
                Assert.Equal(ThermalHeatLevel.Cool, vm2.CurrentThermalHeatLevel);
                Assert.Equal("#ff8e96a4", ((Avalonia.Media.ISolidColorBrush)vm2.ThermalFlameOuterBrush).Color.ToString(), ignoreCase: true);
                Assert.Contains("GPU Hotspot 54.2°C", vm2.ThermalIndicatorTooltip);

                // Warm GPU Hotspot (72.6°C) -> "73°C" and Yellow flame
                vm2.ApplyThermalSnapshot(new ThermalSnapshot(
                    true, "HWiNFO", GpuTempCelsius: 61.0, CpuTempCelsius: 58.0, GpuPowerWatts: 140.0,
                    IsOnBatteryPower: false, BatteryPercent: null, DiagnosticHint: null, GpuHotspotCelsius: 72.6));
                Assert.Equal("73°C", vm2.GpuTempBadgeText);
                Assert.Equal(ThermalHeatLevel.Warm, vm2.CurrentThermalHeatLevel);
                Assert.Equal("#fffacc15", ((Avalonia.Media.ISolidColorBrush)vm2.ThermalFlameOuterBrush).Color.ToString(), ignoreCase: true);

                // Hot GPU Hotspot (86.1°C >= 83°C threshold) -> "86°C" and Red flame
                vm2.ApplyThermalSnapshot(new ThermalSnapshot(
                    true, "MSI Afterburner", GpuTempCelsius: 74.0, CpuTempCelsius: 68.0, GpuPowerWatts: 220.0,
                    IsOnBatteryPower: false, BatteryPercent: null, DiagnosticHint: null, GpuHotspotCelsius: 86.1));
                Assert.Equal("86°C", vm2.GpuTempBadgeText);
                Assert.Equal(ThermalHeatLevel.Hot, vm2.CurrentThermalHeatLevel);
                Assert.Equal("#ffef4444", ((Avalonia.Media.ISolidColorBrush)vm2.ThermalFlameOuterBrush).Color.ToString(), ignoreCase: true);

                // 5. Verify XAML vector paths for flame + GPU SVG parse cleanly
                string xaml = File.ReadAllText(Path.GetFullPath(Path.Combine(
                    AppContext.BaseDirectory, "..", "..", "..", "..", "minK", "Views", "MainWindow.axaml")));
                Assert.Contains("HorizontalScrollBarVisibility=\"Hidden\"", xaml);
                var pathMatches = System.Text.RegularExpressions.Regex.Matches(xaml, @"<Path\b[^>]*\bData=""([^""]+)""");
                Assert.True(pathMatches.Count >= 16);
                foreach (System.Text.RegularExpressions.Match m in pathMatches)
                {
                    var geom = Avalonia.Media.PathGeometry.Parse(m.Groups[1].Value);
                    Assert.NotNull(geom);
                    Assert.NotEmpty(geom.Figures!);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        private sealed class ScriptedHttpHandler : System.Net.Http.HttpMessageHandler
        {
            private readonly Func<System.Net.Http.HttpRequestMessage, int, System.Net.Http.HttpResponseMessage> _responder;
            public int PostAttempts { get; private set; }

            public ScriptedHttpHandler(Func<System.Net.Http.HttpRequestMessage, int, System.Net.Http.HttpResponseMessage> responder)
            {
                _responder = responder;
            }

            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request,
                System.Threading.CancellationToken cancellationToken)
            {
                if (request.Method == System.Net.Http.HttpMethod.Post)
                {
                    PostAttempts++;
                }
                return Task.FromResult(_responder(request, PostAttempts));
            }
        }

        [Fact]
        public async Task ModelWarmupCoordinator_QueuesPromptsDuringFiveMinuteCommissioningWindow_AndSurfaces500AfterExpiry()
        {
            string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"mink-coat-warmup-{Guid.NewGuid():N}.json");
            try
            {
                // 1. minK COAT stamps ModelCommissionedUtc into settings.json
                mink.Coat.Services.CoatProvisioningService.WriteConfigurationToMinkSettings(
                    "http://localhost:11434",
                    "deepseek-coder-v2:16b",
                    16384,
                    "5m",
                    "auto",
                    tempSettingsPath);

                var map = ModelWarmupCoordinator.ReadCommissionedMapFromSettingsFile(tempSettingsPath);
                var commissionedTs = ModelWarmupCoordinator.LookupCommissionedTimestamp("deepseek-coder-v2:16b", map);
                Assert.NotNull(commissionedTs);
                Assert.True(ModelWarmupCoordinator.IsTimestampWithinLeniencyWindow(commissionedTs, DateTimeOffset.UtcNow));

                // 2. Within 5-minute window: two initial HTTP 500s queue with "Waiting for agent to come online..." and succeed on 3rd try
                var waitingMessages = new System.Collections.Generic.List<string>();
                var handlerRecover = new ScriptedHttpHandler((req, attempt) =>
                {
                    if (attempt < 3)
                    {
                        return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
                        {
                            Content = new System.Net.Http.StringContent("""{"error":"loading model runner into VRAM"}""", System.Text.Encoding.UTF8, "application/json")
                        };
                    }
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.StringContent("""{"message":{"content":"Ready!"}}""", System.Text.Encoding.UTF8, "application/x-ndjson")
                    };
                });

                using var httpRecover = new System.Net.Http.HttpClient(handlerRecover);
                using var okResp = await ModelWarmupCoordinator.SendWithCommissioningLeniencyAsync(
                    httpRecover,
                    () => new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, "http://localhost:11434/api/chat"),
                    "http://localhost:11434",
                    "deepseek-coder-v2:16b",
                    map,
                    onWaitingStatus: msg => waitingMessages.Add(msg),
                    retryIntervalOverride: TimeSpan.FromMilliseconds(5));

                Assert.True(okResp.IsSuccessStatusCode);
                Assert.Equal(3, handlerRecover.PostAttempts);
                Assert.Single(waitingMessages);
                Assert.Equal("Waiting for agent to come online...", waitingMessages[0]);

                // 3. Within 5-minute window, if 500 persists past 5 minutes, passes 500 down to user
                DateTimeOffset fakeNow = commissionedTs!.Value.AddSeconds(15);
                var waitingExpired = new System.Collections.Generic.List<string>();
                var handlerAlways500 = new ScriptedHttpHandler((_, attempt) =>
                {
                    fakeNow = fakeNow.AddMinutes(2); // Advances clock past +5m after 3 retries
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)
                    {
                        ReasonPhrase = "Internal Server Error",
                        Content = new System.Net.Http.StringContent("""{"error":"insufficient GPU memory"}""", System.Text.Encoding.UTF8, "application/json")
                    };
                });

                using var httpExpire = new System.Net.Http.HttpClient(handlerAlways500);
                var ex = await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() =>
                    ModelWarmupCoordinator.SendWithCommissioningLeniencyAsync(
                        httpExpire,
                        () => new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, "http://localhost:11434/api/chat"),
                        "http://localhost:11434",
                        "deepseek-coder-v2:16b",
                        map,
                        onWaitingStatus: msg => waitingExpired.Add(msg),
                        retryIntervalOverride: TimeSpan.FromMilliseconds(5),
                        utcNowProvider: () => fakeNow));

                Assert.Equal(System.Net.HttpStatusCode.InternalServerError, ex.StatusCode);
                Assert.Single(waitingExpired);
                Assert.Contains("within 5 minutes (HTTP 500", ex.Message);
                Assert.Contains("insufficient GPU memory", ex.Message);

                // 4. Old model commissioned 2 hours ago fails immediately on 500 without 5-minute wait
                var oldMap = new System.Collections.Generic.Dictionary<string, DateTimeOffset>
                {
                    ["old-coder:7b"] = DateTimeOffset.UtcNow.AddHours(-2)
                };
                var waitingOld = new System.Collections.Generic.List<string>();
                var handlerOld = new ScriptedHttpHandler((req, _) =>
                {
                    if (req.Method == System.Net.Http.HttpMethod.Get)
                    {
                        string oldTags = $$"""{"models":[{"name":"old-coder:7b","modified_at":"{{DateTimeOffset.UtcNow.AddHours(-2):o}}"}]}""";
                        return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                        {
                            Content = new System.Net.Http.StringContent(oldTags, System.Text.Encoding.UTF8, "application/json")
                        };
                    }
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
                });

                using var httpOld = new System.Net.Http.HttpClient(handlerOld);
                await Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() =>
                    ModelWarmupCoordinator.SendWithCommissioningLeniencyAsync(
                        httpOld,
                        () => new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, "http://localhost:11434/api/chat"),
                        "http://localhost:11434",
                        "old-coder:7b",
                        oldMap,
                        onWaitingStatus: msg => waitingOld.Add(msg),
                        retryIntervalOverride: TimeSpan.FromMilliseconds(5)));

                Assert.Equal(1, handlerOld.PostAttempts);
                Assert.Empty(waitingOld);

                // 5. CLI-pulled model (not in settings.json, but /api/tags modified_at is 20s ago) also gets leniency
                var waitingCli = new System.Collections.Generic.List<string>();
                var handlerCli = new ScriptedHttpHandler((req, attempt) =>
                {
                    if (req.Method == System.Net.Http.HttpMethod.Get)
                    {
                        string freshTags = $$"""{"models":[{"name":"qwen2.5-coder:14b","modified_at":"{{DateTimeOffset.UtcNow.AddSeconds(-20):o}}"}]}""";
                        return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                        {
                            Content = new System.Net.Http.StringContent(freshTags, System.Text.Encoding.UTF8, "application/json")
                        };
                    }
                    if (attempt == 1)
                    {
                        return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
                    }
                    return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK);
                });

                using var httpCli = new System.Net.Http.HttpClient(handlerCli);
                using var cliOk = await ModelWarmupCoordinator.SendWithCommissioningLeniencyAsync(
                    httpCli,
                    () => new System.Net.Http.HttpRequestMessage(System.Net.Http.HttpMethod.Post, "http://localhost:11434/api/chat"),
                    "http://localhost:11434",
                    "qwen2.5-coder:14b",
                    commissionedTimestampsUtc: null,
                    onWaitingStatus: msg => waitingCli.Add(msg),
                    retryIntervalOverride: TimeSpan.FromMilliseconds(5));

                Assert.True(cliOk.IsSuccessStatusCode);
                Assert.Equal(2, handlerCli.PostAttempts);
                Assert.Single(waitingCli);
            }
            finally
            {
                if (File.Exists(tempSettingsPath))
                {
                    File.Delete(tempSettingsPath);
                }
            }
        }

        [Fact]
        public void ChromeTabSwitcher_FiltersOpenAndRecentlyClosedTabs_AndRestoresClosedBuffers()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"mink-tabs-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsSvc = new SettingsService(Path.Combine(tempDir, "settings.json"));
                var vm = new MainViewModel(settingsSvc);

                string diskJs = Path.Combine(tempDir, "mesh-shader.js");
                File.WriteAllText(diskJs, "export const fresnel = 1.0;");
                vm.OpenFileFromPath(diskJs);

                vm.CreateNewTabOfTypeCommand.Execute("python");
                var pyTab = vm.ActiveTab!;
                pyTab.Content = "def compute_wave(): return 42";

                // Close the unsaved Python scratch tab -> moves to RecentlyClosedTabs
                vm.CloseTabCommand.Execute(pyTab);
                Assert.Single(vm.RecentlyClosedTabs);
                Assert.Equal("untitled-1.py", vm.RecentlyClosedTabs[0].Title);
                Assert.Contains("just now", vm.RecentlyClosedTabs[0].FormatSubtitle(DateTimeOffset.UtcNow));

                // QueryTabSwitcher filters both Open Tabs and Recently Closed
                var (allOpen, allClosed) = vm.QueryTabSwitcher("");
                Assert.Contains(allOpen, t => t.Title == "mesh-shader.js");
                Assert.Contains(allClosed, c => c.Title == "untitled-1.py");

                var (pyOpen, pyClosed) = vm.QueryTabSwitcher("untitled-1.py");
                Assert.Empty(pyOpen);
                Assert.Single(pyClosed);

                // Ctrl+Shift+T (ReopenLastClosedTabCommand) restores the closed Python tab with its unsaved code intact
                vm.ReopenLastClosedTabCommand.Execute(null);
                Assert.Equal("untitled-1.py", vm.ActiveTab!.Title);
                Assert.Equal("def compute_wave(): return 42", vm.ActiveTab.Content);
                Assert.Empty(vm.RecentlyClosedTabs);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void DynamicMenuFlyout_PersistentObservableItemsSource_PopulatesPresenterOnFirstAndRepeatedOpenings()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), $"mink-flyout-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var settingsSvc = new SettingsService(Path.Combine(tempDir, "settings.json"));
                var vm = new MainViewModel(settingsSvc);

                // Bind a persistent ObservableCollection<object> to MenuFlyout.ItemsSource BEFORE CreatePresenter()
                // (regression guard against Avalonia 11.1.3's empty ItemCollection / ItemsSourceView.Empty bug).
                var backingItems = new System.Collections.ObjectModel.ObservableCollection<object>();
                var flyout = new Avalonia.Controls.MenuFlyout
                {
                    ItemsSource = backingItems
                };

                void PopulateFromVm()
                {
                    backingItems.Clear();
                    var ordered = vm.GetOrderedNewFileTypes();
                    var primary = ordered.Take(12).ToList();
                    bool anyUsed = primary.Any(p => p.UsageCount > 0);
                    bool dividerInserted = false;
                    foreach (var spec in primary)
                    {
                        if (anyUsed && !dividerInserted && spec.UsageCount == 0)
                        {
                            backingItems.Add(new Avalonia.Controls.Separator());
                            dividerInserted = true;
                        }
                        backingItems.Add(new Avalonia.Controls.MenuItem { Header = spec.DisplayName, Tag = spec.TypeKey });
                    }
                    backingItems.Add(new Avalonia.Controls.Separator());
                    backingItems.Add(new Avalonia.Controls.MenuItem { Header = "More File Types" });
                }

                flyout.Opening += (_, _) => PopulateFromVm();

                // Simulate Avalonia PopupFlyoutBase.ShowAtCore exact call order:
                // 1) CreatePresenter() runs while popup child is null (BEFORE Opening)
                var createPresenter = typeof(Avalonia.Controls.MenuFlyout).GetMethod(
                    "CreatePresenter",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                var cancelOpening = typeof(Avalonia.Controls.Primitives.PopupFlyoutBase).GetMethod(
                    "CancelOpening",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;

                var presenter = (Avalonia.Controls.ItemsControl)createPresenter.Invoke(flyout, null)!;
                bool cancelledFirst = (bool)cancelOpening.Invoke(flyout, null)!;

                Assert.False(cancelledFirst);
                Assert.Equal(14, presenter.ItemCount); // 12 primary types + separator + "More File Types"
                Assert.Equal("html", ((Avalonia.Controls.MenuItem)backingItems[0]).Tag);

                // Create a Python tab -> bumps Python usage count -> 2nd Opening promotes Python to #1 + adds usage divider
                vm.CreateNewTabOfTypeCommand.Execute("python");
                bool cancelledSecond = (bool)cancelOpening.Invoke(flyout, null)!;

                Assert.False(cancelledSecond);
                Assert.Equal(15, presenter.ItemCount); // 12 primary + used/unused divider + separator + "More File Types"
                Assert.Equal("python", ((Avalonia.Controls.MenuItem)backingItems[0]).Tag);
                Assert.IsType<Avalonia.Controls.Separator>(backingItems[1]);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }
    }
}

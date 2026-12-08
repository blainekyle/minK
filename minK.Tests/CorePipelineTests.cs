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
            Assert.Equal("1.1.1", UpdateService.CurrentVersion);
            Assert.True(UpdateService.IsVersionNewer("v1.1.2", "1.1.1"));
            Assert.True(UpdateService.IsVersionNewer("v1.2", "1.1.1"));
            Assert.False(UpdateService.IsVersionNewer("v1.1.1", "1.1.1"));
            Assert.False(UpdateService.IsVersionNewer("v1.1.0", "1.1.1"));
            Assert.False(UpdateService.IsVersionNewer("v1.1.1-rc1", "1.1.1"));

            const string releaseJson = """
            {
              "tag_name": "v1.2.0",
              "name": "minK v1.2.0",
              "body": "Added auto-updater and performance improvements.",
              "html_url": "https://github.com/blainekyle/minK/releases/tag/v1.2.0",
              "assets": [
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
    }
}

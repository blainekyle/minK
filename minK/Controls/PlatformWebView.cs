using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Web.WebView2.Core;
using mink.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;

namespace mink.Controls
{
    public class PlatformWebView : NativeControlHost, IWebSurface
    {
        private static Task<CoreWebView2Environment>? _sharedEnvTask;
        private static bool _usingDedicatedInstanceProfile;
        private static readonly object _envLock = new();

        private IntPtr _childHwnd;
        private CoreWebView2Controller? _controller;
        private CoreWebView2? _webView;
        private bool _isDestroyed;
        private bool _isReady;

        private readonly Dictionary<string, string> _virtualHosts = new(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<Func<Task>> _pendingOperations = new();

        public bool AllowDefaultContextMenu { get; set; } = true;
        public bool AllowBrowserZoom { get; set; } = true;
        public bool EnableInspectInCodeMenu { get; set; } = false;
        public bool UseDarkCanvas { get; set; } = false;

        public bool IsReady => _isReady;
        public event EventHandler? SurfaceReady;
        public event EventHandler<string>? WebMessageReceived;

        public PlatformWebView()
        {
            LayoutUpdated += OnLayoutUpdated;
            PropertyChanged += OnControlPropertyChanged;
        }

        private static Task<CoreWebView2Environment> GetSharedEnvironmentAsync(bool forceDedicatedInstanceProfile = false)
        {
            lock (_envLock)
            {
                if (forceDedicatedInstanceProfile && !_usingDedicatedInstanceProfile)
                {
                    _usingDedicatedInstanceProfile = true;
                    _sharedEnvTask = null;
                }

                if (_sharedEnvTask == null || _sharedEnvTask.IsFaulted)
                {
                    string baseRoot = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "minK");

                    CleanupStaleInstanceProfiles(Path.Combine(baseRoot, "ChromiumData-Instances"));

                    string userDataDir = (_usingDedicatedInstanceProfile || Program.IsDedicatedInstance)
                        ? Path.Combine(baseRoot, "ChromiumData-Instances", $"pid-{Environment.ProcessId}")
                        : Path.Combine(baseRoot, "ChromiumData");

                    Directory.CreateDirectory(userDataDir);

                    var options = new CoreWebView2EnvironmentOptions(
                        additionalBrowserArguments: "--disable-features=msSmartScreenProtection --no-first-run --disable-background-networking");

                    _sharedEnvTask = CoreWebView2Environment.CreateAsync(
                        browserExecutableFolder: null,
                        userDataFolder: userDataDir,
                        options: options);
                }
                return _sharedEnvTask;
            }
        }

        private static void CleanupStaleInstanceProfiles(string instancesRoot)
        {
            try
            {
                if (!Directory.Exists(instancesRoot)) return;
                int selfPid = Environment.ProcessId;
                foreach (string dir in Directory.GetDirectories(instancesRoot, "pid-*"))
                {
                    string folderName = Path.GetFileName(dir);
                    if (int.TryParse(folderName.AsSpan(4), out int pid) && pid != selfPid)
                    {
                        bool alive = false;
                        try
                        {
                            using var p = System.Diagnostics.Process.GetProcessById(pid);
                            alive = !p.HasExited;
                        }
                        catch
                        {
                            alive = false;
                        }

                        if (!alive)
                        {
                            try { Directory.Delete(dir, recursive: true); } catch { }
                        }
                    }
                }
            }
            catch
            {
            }
        }

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            _isDestroyed = false;

            if (OperatingSystem.IsWindows())
            {
                int w = Math.Max(1, (int)Bounds.Width);
                int h = Math.Max(1, (int)Bounds.Height);

                _childHwnd = Win32Interop.CreateWindowExW(
                    0,
                    "Static",
                    "",
                    Win32Interop.WS_CHILD | Win32Interop.WS_VISIBLE | Win32Interop.WS_CLIPCHILDREN,
                    0, 0, w, h,
                    parent.Handle,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero);

                Dispatcher.UIThread.Post(() => _ = InitializeWindowsWebViewAsync(_childHwnd));
                return new PlatformHandle(_childHwnd, "HWND");
            }

            return base.CreateNativeControlCore(parent);
        }

        protected override void DestroyNativeControlCore(IPlatformHandle control)
        {
            _isDestroyed = true;
            _isReady = false;

            try
            {
                if (_webView != null)
                {
                    _webView.WebMessageReceived -= OnCoreWebMessageReceived;
                    _webView.NavigationCompleted -= OnCoreNavigationCompleted;
                    _webView.WebResourceRequested -= OnCoreWebResourceRequested;
                    _webView = null;
                }

                if (_controller != null)
                {
                    _controller.Close();
                    _controller = null;
                }
            }
            catch
            {
                // Ignore teardown exceptions
            }

            if (OperatingSystem.IsWindows() && _childHwnd != IntPtr.Zero)
            {
                Win32Interop.DestroyWindow(_childHwnd);
                _childHwnd = IntPtr.Zero;
            }
            else
            {
                base.DestroyNativeControlCore(control);
            }
        }

        private async Task InitializeWindowsWebViewAsync(IntPtr hwnd)
        {
            try
            {
                var env = await GetSharedEnvironmentAsync();
                if (_isDestroyed || hwnd == IntPtr.Zero) return;

                CoreWebView2Controller controller;
                try
                {
                    controller = await env.CreateCoreWebView2ControllerAsync(hwnd);
                }
                catch (COMException)
                {
                    // Primary ChromiumData profile is in use by another minK window/instance -> switch to per-process profile
                    env = await GetSharedEnvironmentAsync(forceDedicatedInstanceProfile: true);
                    if (_isDestroyed || hwnd == IntPtr.Zero) return;
                    controller = await env.CreateCoreWebView2ControllerAsync(hwnd);
                }
                if (_isDestroyed)
                {
                    controller.Close();
                    return;
                }

                _controller = controller;
                ApplyNativeControllerBackground(UseDarkCanvas);

                _webView = _controller.CoreWebView2;
                _webView.Settings.AreDefaultContextMenusEnabled = AllowDefaultContextMenu;
                _webView.Settings.IsStatusBarEnabled = false;
                _webView.Settings.AreDevToolsEnabled = true;
                _webView.Settings.IsZoomControlEnabled = AllowBrowserZoom;
                _webView.WebMessageReceived += OnCoreWebMessageReceived;
                _webView.NavigationCompleted += OnCoreNavigationCompleted;
                _webView.AddWebResourceRequestedFilter("https://mink.b64/*", CoreWebView2WebResourceContext.All);
                _webView.WebResourceRequested += OnCoreWebResourceRequested;

                if (EnableInspectInCodeMenu)
                {
                    _webView.ContextMenuRequested += OnCoreContextMenuRequested;
                    await _webView.AddScriptToExecuteOnDocumentCreatedAsync("""
                        window.addEventListener('contextmenu', function(e) {
                            try {
                                var el = e.target;
                                if (!el) {
                                    window.__mink_last_context_target = null;
                                    return;
                                }
                                var attrs = {};
                                if (el.attributes) {
                                    for (var i = 0; i < el.attributes.length; i++) {
                                        var a = el.attributes[i];
                                        attrs[a.name] = a.value;
                                    }
                                }
                                var classes = [];
                                if (el.classList) {
                                    for (var c = 0; c < el.classList.length; c++) {
                                        classes.push(el.classList[c]);
                                    }
                                }
                                var sourceLine = null;
                                if (el.closest) {
                                    var lineHost = el.closest('[data-source-line]');
                                    if (lineHost) {
                                        var parsed = parseInt(lineHost.getAttribute('data-source-line'), 10);
                                        if (!isNaN(parsed) && parsed > 0) sourceLine = parsed;
                                    }
                                }
                                var text = (el.innerText || el.textContent || '').trim();
                                if (text.length > 80) text = text.substring(0, 80);
                                window.__mink_last_context_target = {
                                    type: 'inspectInCode',
                                    found: true,
                                    tagName: (el.tagName || '').toLowerCase(),
                                    id: el.id || null,
                                    classes: classes,
                                    attributes: attrs,
                                    textSnippet: text,
                                    sourceLine: sourceLine
                                };
                            } catch (err) {
                                window.__mink_last_context_target = null;
                            }
                        }, true);
                    """);
                }

                foreach (var kvp in _virtualHosts)
                {
                    if (Directory.Exists(kvp.Value))
                    {
                        _webView.SetVirtualHostNameToFolderMapping(
                            kvp.Key,
                            kvp.Value,
                            CoreWebView2HostResourceAccessKind.Allow);
                    }
                }

                SyncBoundsAndVisibility();
                _isReady = true;

                while (_pendingOperations.Count > 0)
                {
                    var op = _pendingOperations.Dequeue();
                    await op();
                }

                SurfaceReady?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PlatformWebView] Initialization error: {ex.Message}");
            }
        }

        private void OnCoreWebResourceRequested(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
        {
            try
            {
                if (_webView != null && Base64PreviewAssetRegistry.TryResolve(e.Request?.Uri, out var asset))
                {
                    var stream = new MemoryStream(asset.Bytes, writable: false);
                    string headers =
                        $"Content-Type: {asset.MimeType}\r\n" +
                        "Cache-Control: public, max-age=31536000, immutable\r\n" +
                        "Access-Control-Allow-Origin: *";
                    e.Response = _webView.Environment.CreateWebResourceResponse(stream, 200, "OK", headers);
                }
            }
            catch
            {
                // Fall back to default WebView2 handling on stream failure
            }
        }

        private void OnCoreWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            try
            {
                string payload;
                try
                {
                    payload = e.TryGetWebMessageAsString();
                }
                catch (ArgumentException)
                {
                    payload = e.WebMessageAsJson;
                }

                if (!string.IsNullOrEmpty(payload))
                {
                    WebMessageReceived?.Invoke(this, payload);
                }
            }
            catch
            {
                // Ignore malformed message
            }
        }

        private void OnControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (e.Property == BoundsProperty || e.Property == IsVisibleProperty)
            {
                SyncBoundsAndVisibility();
            }
        }

        private void OnLayoutUpdated(object? sender, EventArgs e)
        {
            SyncBoundsAndVisibility();
        }

        private void SyncBoundsAndVisibility()
        {
            if (_controller == null || _isDestroyed) return;

            bool effectivelyVisible = this.IsEffectivelyVisible && Bounds.Width > 1 && Bounds.Height > 1;
            if (_controller.IsVisible != effectivelyVisible)
            {
                _controller.IsVisible = effectivelyVisible;
            }

            if (!effectivelyVisible) return;

            double scale = this.GetVisualRoot()?.RenderScaling ?? 1.0;
            int pxWidth = Math.Max(1, (int)Math.Round(Bounds.Width * scale));
            int pxHeight = Math.Max(1, (int)Math.Round(Bounds.Height * scale));

            if (OperatingSystem.IsWindows() && _childHwnd != IntPtr.Zero)
            {
                Win32Interop.MoveWindow(_childHwnd, 0, 0, pxWidth, pxHeight, true);
            }

            var current = _controller.Bounds;
            if (current.Width != pxWidth || current.Height != pxHeight || current.X != 0 || current.Y != 0)
            {
                _controller.Bounds = new System.Drawing.Rectangle(0, 0, pxWidth, pxHeight);
            }
        }

        public void MapLocalFolder(string virtualHostName, string folderPath)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => MapLocalFolder(virtualHostName, folderPath));
                return;
            }

            _virtualHosts[virtualHostName] = folderPath;
            if (_webView != null && Directory.Exists(folderPath))
            {
                _webView.SetVirtualHostNameToFolderMapping(
                    virtualHostName,
                    folderPath,
                    CoreWebView2HostResourceAccessKind.Allow);
            }
        }

        public Task NavigateAsync(string url)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return Dispatcher.UIThread.InvokeAsync(() => NavigateAsync(url));
            }

            if (_isReady && _webView != null)
            {
                _webView.Navigate(url);
                return Task.CompletedTask;
            }

            _pendingOperations.Enqueue(() =>
            {
                _webView?.Navigate(url);
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }

        public Task NavigateToStringAsync(string htmlContent)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return Dispatcher.UIThread.InvokeAsync(() => NavigateToStringAsync(htmlContent));
            }

            if (_isReady && _webView != null)
            {
                _webView.NavigateToString(htmlContent);
                return Task.CompletedTask;
            }

            _pendingOperations.Enqueue(() =>
            {
                _webView?.NavigateToString(htmlContent);
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }

        public Task PostJsonMessageAsync(string jsonPayload)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return Dispatcher.UIThread.InvokeAsync(() => PostJsonMessageAsync(jsonPayload));
            }

            if (_isReady && _webView != null)
            {
                _webView.PostWebMessageAsJson(jsonPayload);
                return Task.CompletedTask;
            }

            _pendingOperations.Enqueue(() =>
            {
                _webView?.PostWebMessageAsJson(jsonPayload);
                return Task.CompletedTask;
            });
            return Task.CompletedTask;
        }

        public async Task<string?> ExecuteScriptAsync(string javascript)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return await Dispatcher.UIThread.InvokeAsync(() => ExecuteScriptAsync(javascript));
            }

            if (_isReady && _webView != null)
            {
                return await _webView.ExecuteScriptAsync(javascript);
            }

            var tcs = new TaskCompletionSource<string?>();
            _pendingOperations.Enqueue(async () =>
            {
                if (_webView != null)
                {
                    string res = await _webView.ExecuteScriptAsync(javascript);
                    tcs.TrySetResult(res);
                }
                else
                {
                    tcs.TrySetResult(null);
                }
            });
            return await tcs.Task;
        }

        public Task ReloadAsync()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                return Dispatcher.UIThread.InvokeAsync(ReloadAsync);
            }

            if (_isReady && _webView != null)
            {
                _webView.Reload();
            }
            return Task.CompletedTask;
        }

        private void ApplyNativeControllerBackground(bool darkCanvas)
        {
            if (_controller == null || _isDestroyed) return;

            if (darkCanvas)
            {
                _controller.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 30, 30, 30);
            }
            else
            {
                // Nudge past WebView2's internal C++ cached-white equality short-circuit so DirectComposition
                // always receives an explicit opaque 0xFFFFFFFF backdrop update instead of staying transparent.
                _controller.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 254, 254, 255);
                _controller.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 255, 255, 255);
            }
        }

        public void SetDefaultBackgroundColor(bool darkCanvas)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => SetDefaultBackgroundColor(darkCanvas));
                return;
            }

            UseDarkCanvas = darkCanvas;
            ApplyNativeControllerBackground(darkCanvas);

            if (EnableInspectInCodeMenu && _isReady && _webView != null)
            {
                _ = ApplyCanvasSchemeToDocumentAsync(darkCanvas);
            }
        }

        private void OnCoreNavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (EnableInspectInCodeMenu && _isReady && _webView != null)
            {
                _ = ApplyCanvasSchemeToDocumentAsync(UseDarkCanvas);
            }
        }

        private Task ApplyCanvasSchemeToDocumentAsync(bool enableDark)
        {
            if (_webView == null || !_isReady) return Task.CompletedTask;

            string darkFlag = enableDark ? "true" : "false";
            string script = $$"""
            (function() {
                var enableDark = {{darkFlag}};
                var oldDark = document.getElementById('__mink_dark_canvas');
                if (oldDark) oldDark.remove();

                var st = document.getElementById('__mink_canvas_scheme');
                if (!st) {
                    st = document.createElement('style');
                    st.id = '__mink_canvas_scheme';
                    (document.head || document.documentElement).prepend(st);
                }

                var opaqueRule = enableDark
                    ? ':where(:root){color-scheme:dark;background-color:#1e1e1e;color:#e2e8f0;}'
                    : ':where(:root){color-scheme:light;background-color:#ffffff;color:#000000;}';
                var probeRule = enableDark
                    ? ':where(:root){color-scheme:dark;color:#e2e8f0;}'
                    : ':where(:root){color-scheme:light;color:#000000;}';

                st.textContent = probeRule;
                if (document.body && window.getComputedStyle) {
                    var htmlCs = window.getComputedStyle(document.documentElement);
                    var bodyCs = window.getComputedStyle(document.body);
                    var isTransp = function(c) { return !c || c === 'transparent' || c === 'rgba(0, 0, 0, 0)'; };
                    var htmlHasBg = !isTransp(htmlCs.backgroundColor) || (htmlCs.backgroundImage && htmlCs.backgroundImage !== 'none');
                    var bodyHasBg = !isTransp(bodyCs.backgroundColor) || (bodyCs.backgroundImage && bodyCs.backgroundImage !== 'none');
                    if (!htmlHasBg && !bodyHasBg) {
                        st.textContent = opaqueRule;
                    }
                } else {
                    st.textContent = opaqueRule;
                }
            })();
            """;

            return _webView.ExecuteScriptAsync(script);
        }

        public void Focus()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(Focus);
                return;
            }

            if (_controller != null && _isReady)
            {
                _controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
            }
        }

        private void OnCoreContextMenuRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs e)
        {
            var env = _webView?.Environment;
            if (env == null) return;

            var deferral = e.GetDeferral();

            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    var loc = e.Location;
                    double scale = this.GetVisualRoot()?.RenderScaling ?? 1.0;
                    double cssX = loc.X / scale;
                    double cssY = loc.Y / scale;

                    // Query element details at context click coordinates via injected script or fallback to elementFromPoint
                    string queryScript = $$"""
                    (function() {
                        var el = window.__mink_last_context_target
                            ? null
                            : (document.elementFromPoint({{loc.X}}, {{loc.Y}}) || document.elementFromPoint({{cssX.ToString(System.Globalization.CultureInfo.InvariantCulture)}}, {{cssY.ToString(System.Globalization.CultureInfo.InvariantCulture)}}));

                        if (window.__mink_last_context_target) {
                            return JSON.stringify(window.__mink_last_context_target);
                        }

                        if (!el) return JSON.stringify({ type: 'inspectInCode', found: false });
                        var attrs = {};
                        if (el.attributes) {
                            for (var i = 0; i < el.attributes.length; i++) {
                                var a = el.attributes[i];
                                attrs[a.name] = a.value;
                            }
                        }
                        var classes = [];
                        if (el.classList) {
                            for (var c = 0; c < el.classList.length; c++) {
                                classes.push(el.classList[c]);
                            }
                        }
                        var sourceLine = null;
                        if (el.closest) {
                            var lineHost = el.closest('[data-source-line]');
                            if (lineHost) {
                                var parsed = parseInt(lineHost.getAttribute('data-source-line'), 10);
                                if (!isNaN(parsed) && parsed > 0) sourceLine = parsed;
                            }
                        }
                        var text = (el.innerText || el.textContent || '').trim();
                        if (text.length > 80) text = text.substring(0, 80);
                        return JSON.stringify({
                            type: 'inspectInCode',
                            found: true,
                            tagName: (el.tagName || '').toLowerCase(),
                            id: el.id || null,
                            classes: classes,
                            attributes: attrs,
                            textSnippet: text,
                            sourceLine: sourceLine
                        });
                    })()
                    """;

                    string? rawScriptResult = await ExecuteScriptAsync(queryScript);
                    string? inspectJson = null;
                    if (!string.IsNullOrEmpty(rawScriptResult))
                    {
                        try
                        {
                            // ExecuteScriptAsync returns a JSON-encoded string literal e.g. "\"{\\\"type\\\":...}\""
                            inspectJson = JsonSerializer.Deserialize<string>(rawScriptResult) ?? rawScriptResult;
                        }
                        catch
                        {
                            inspectJson = rawScriptResult;
                        }
                    }

                    // Clear default browser menu items to create a clean, editor-focused menu
                    e.MenuItems.Clear();

                    // 1. Inspect in minK Editor
                    var inspectItem = env.CreateContextMenuItem(
                        "🔍 Inspect in Editor",
                        null,
                        CoreWebView2ContextMenuItemKind.Command);

                    inspectItem.CustomItemSelected += (_, _) =>
                    {
                        if (!string.IsNullOrEmpty(inspectJson))
                        {
                            WebMessageReceived?.Invoke(this, inspectJson);
                        }
                    };
                    e.MenuItems.Add(inspectItem);

                    // Separator
                    var sep1 = env.CreateContextMenuItem(
                        "",
                        null,
                        CoreWebView2ContextMenuItemKind.Separator);
                    e.MenuItems.Add(sep1);

                    // 2. Inspect with DevTools (optional secondary option)
                    var devToolsItem = env.CreateContextMenuItem(
                        "🛠 Inspect with DevTools",
                        null,
                        CoreWebView2ContextMenuItemKind.Command);
                    devToolsItem.CustomItemSelected += (_, _) =>
                    {
                        _webView?.OpenDevToolsWindow();
                    };
                    e.MenuItems.Add(devToolsItem);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[PlatformWebView] Context menu error: {ex.Message}");
                }
                finally
                {
                    deferral.Complete();
                }
            });
        }

        private static class Win32Interop
        {
            public const int WS_CHILD = 0x40000000;
            public const int WS_VISIBLE = 0x10000000;
            public const int WS_CLIPCHILDREN = 0x02000000;

            [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr CreateWindowExW(
                int dwExStyle,
                string lpClassName,
                string lpWindowName,
                int dwStyle,
                int x,
                int y,
                int nWidth,
                int nHeight,
                IntPtr hWndParent,
                IntPtr hMenu,
                IntPtr hInstance,
                IntPtr lpParam);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool DestroyWindow(IntPtr hWnd);

            [DllImport("user32.dll", SetLastError = true)]
            [return: MarshalAs(UnmanagedType.Bool)]
            public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
        }
    }
}

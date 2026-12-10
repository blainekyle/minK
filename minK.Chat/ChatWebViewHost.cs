using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Web.WebView2.Core;
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace mink.Chat
{
    public class ChatWebViewHost : NativeControlHost
    {
        private static Task<CoreWebView2Environment>? _sharedEnvTask;
        private static readonly object _envLock = new();

        private IntPtr _childHwnd;
        private CoreWebView2Controller? _controller;
        private CoreWebView2? _webView;
        private bool _isDestroyed;
        private bool _isReady;
        private readonly Queue<Action> _pendingOps = new();

        public event EventHandler<string>? WebMessageReceived;
        public event EventHandler? SurfaceReady;

        public ChatWebViewHost()
        {
            LayoutUpdated += (_, _) => SyncBoundsAndVisibility();
            PropertyChanged += (_, e) =>
            {
                if (e.Property == BoundsProperty || e.Property == IsVisibleProperty)
                {
                    SyncBoundsAndVisibility();
                }
            };
        }

        private static Task<CoreWebView2Environment> GetSharedEnvironmentAsync()
        {
            lock (_envLock)
            {
                if (_sharedEnvTask == null || _sharedEnvTask.IsFaulted)
                {
                    string userDataDir = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "minK",
                        "ChatChromiumData");
                    Directory.CreateDirectory(userDataDir);

                    var options = new CoreWebView2EnvironmentOptions(
                        additionalBrowserArguments: "--disable-features=msSmartScreenProtection --no-first-run --disable-background-networking");

                    _sharedEnvTask = CoreWebView2Environment.CreateAsync(null, userDataDir, options);
                }
                return _sharedEnvTask;
            }
        }

        protected override IPlatformHandle CreateNativeControlCore(IPlatformHandle parent)
        {
            _isDestroyed = false;
            if (OperatingSystem.IsWindows())
            {
                int w = Math.Max(1, (int)Bounds.Width);
                int h = Math.Max(1, (int)Bounds.Height);

                _childHwnd = CreateWindowExW(
                    0, "Static", "",
                    0x40000000 | 0x10000000 | 0x02000000,
                    0, 0, w, h,
                    parent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);

                Dispatcher.UIThread.Post(() => _ = InitWebViewAsync(_childHwnd));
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
                _controller?.Close();
                _controller = null;
                _webView = null;
            }
            catch { }

            if (OperatingSystem.IsWindows() && _childHwnd != IntPtr.Zero)
            {
                DestroyWindow(_childHwnd);
                _childHwnd = IntPtr.Zero;
            }
            else
            {
                base.DestroyNativeControlCore(control);
            }
        }

        private async Task InitWebViewAsync(IntPtr hwnd)
        {
            try
            {
                var env = await GetSharedEnvironmentAsync();
                if (_isDestroyed || hwnd == IntPtr.Zero) return;

                var controller = await env.CreateCoreWebView2ControllerAsync(hwnd);
                if (_isDestroyed)
                {
                    controller.Close();
                    return;
                }

                _controller = controller;
                _controller.DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 30, 30, 30);

                _webView = _controller.CoreWebView2;
                _webView.Settings.IsStatusBarEnabled = false;
                _webView.Settings.AreDefaultContextMenusEnabled = true;
                _webView.Settings.IsZoomControlEnabled = true;
                _webView.WebMessageReceived += (_, e) =>
                {
                    try
                    {
                        string msg;
                        try { msg = e.TryGetWebMessageAsString(); }
                        catch { msg = e.WebMessageAsJson; }
                        if (!string.IsNullOrEmpty(msg))
                        {
                            WebMessageReceived?.Invoke(this, msg);
                        }
                    }
                    catch { }
                };

                string chatRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot", "chat");
                if (Directory.Exists(chatRoot))
                {
                    _webView.SetVirtualHostNameToFolderMapping(
                        "mink.chat",
                        chatRoot,
                        CoreWebView2HostResourceAccessKind.Allow);
                }

                SyncBoundsAndVisibility();
                _isReady = true;

                while (_pendingOps.Count > 0)
                {
                    _pendingOps.Dequeue()();
                }

                _webView.Navigate("https://mink.chat/index.html?v=1.2.0");
                SurfaceReady?.Invoke(this, EventArgs.Empty);
            }
            catch
            {
            }
        }

        public void PostJsonMessage(string json)
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(() => PostJsonMessage(json));
                return;
            }

            if (_isReady && _webView != null)
            {
                _webView.PostWebMessageAsJson(json);
                return;
            }

            _pendingOps.Enqueue(() => _webView?.PostWebMessageAsJson(json));
        }

        private void SyncBoundsAndVisibility()
        {
            if (_controller == null || _isDestroyed) return;
            bool visible = IsEffectivelyVisible && Bounds.Width > 1 && Bounds.Height > 1;
            if (_controller.IsVisible != visible)
            {
                _controller.IsVisible = visible;
            }
            if (!visible) return;

            double scale = this.GetVisualRoot()?.RenderScaling ?? 1.0;
            int w = Math.Max(1, (int)Math.Round(Bounds.Width * scale));
            int h = Math.Max(1, (int)Math.Round(Bounds.Height * scale));

            if (OperatingSystem.IsWindows() && _childHwnd != IntPtr.Zero)
            {
                MoveWindow(_childHwnd, 0, 0, w, h, true);
            }

            var cur = _controller.Bounds;
            if (cur.Width != w || cur.Height != h || cur.X != 0 || cur.Y != 0)
            {
                _controller.Bounds = new System.Drawing.Rectangle(0, 0, w, h);
            }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowExW(
            int dwExStyle, string lpClassName, string lpWindowName, int dwStyle,
            int x, int y, int nWidth, int nHeight,
            IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int nWidth, int nHeight, bool bRepaint);
    }
}

using Avalonia;
using mink.Coat.Services;
using System;
using System.Linq;
using System.Threading;

namespace mink.Coat;

sealed class Program
{
    private static Mutex? _runningAppMutex;

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--uninstall-chat-shortcuts", StringComparison.OrdinalIgnoreCase)))
        {
            ShortcutInstallerService.RemoveChatAppShortcutsAndRegistration();
            return 0;
        }

        if (OperatingSystem.IsWindows())
        {
            try { _runningAppMutex = new Mutex(initiallyOwned: false, @"Local\minK_COAT_Running_Mutex"); } catch { }
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            return 0;
        }
        finally
        {
            _runningAppMutex?.Dispose();
            _runningAppMutex = null;
        }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

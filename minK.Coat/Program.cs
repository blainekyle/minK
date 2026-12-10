using Avalonia;
using mink.Coat.Services;
using System;
using System.Linq;

namespace mink.Coat;

sealed class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--uninstall-chat-shortcuts", StringComparison.OrdinalIgnoreCase)))
        {
            ShortcutInstallerService.RemoveChatAppShortcutsAndRegistration();
            return 0;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}

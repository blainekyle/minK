using Avalonia;
using System;
using System.Threading;

namespace mink.Chat;

sealed class Program
{
    private static Mutex? _runningAppMutex;

    [STAThread]
    public static void Main(string[] args)
    {
        if (OperatingSystem.IsWindows())
        {
            try { _runningAppMutex = new Mutex(initiallyOwned: false, @"Local\minK_Chat_Running_Mutex"); } catch { }
        }

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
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

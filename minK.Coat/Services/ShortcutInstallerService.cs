using Microsoft.Win32;
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace mink.Coat.Services
{
    /// <summary>
    /// Creates or removes optional Windows Start Menu &amp; Desktop .lnk shortcuts and registers
    /// "minK Chat" in HKCU\...\Uninstall so Windows treats the local model chatbot as a first-class
    /// user-installed desktop application (with zero Administrator/UAC elevation required).
    /// </summary>
    public static class ShortcutInstallerService
    {
        private const string UninstallSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\minKChat";
        private const string ShortcutFileName = "minK Chat.lnk";

        public static string StartMenuShortcutPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            ShortcutFileName);

        public static string DesktopShortcutPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            ShortcutFileName);

        public static (bool HasStartMenu, bool HasDesktop) CheckExistingShortcuts()
        {
            return (File.Exists(StartMenuShortcutPath), File.Exists(DesktopShortcutPath));
        }

        public static string? LocateChatExecutable()
        {
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
            {
                Path.Combine(baseDir, "minKChat.exe"),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "minK.Chat", "bin", "Release", "net8.0", "minKChat.exe")),
                Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "minK.Chat", "bin", "Debug", "net8.0", "minKChat.exe")),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "minK COAT", "minKChat.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "minK COAT", "minKChat.exe")
            };

            foreach (string path in candidates)
            {
                if (File.Exists(path)) return path;
            }
            return null;
        }

        public static void ApplyShortcutPreferences(
            string chatExePath,
            string activeModelLabel,
            bool installStartMenuAndOsAppEntry,
            bool installDesktopShortcut)
        {
            if (!OperatingSystem.IsWindows() || !File.Exists(chatExePath)) return;

            string workDir = Path.GetDirectoryName(chatExePath) ?? AppContext.BaseDirectory;
            string description = $"minK Chat — Local offline coding chatbot ({activeModelLabel})";

            if (installStartMenuAndOsAppEntry)
            {
                CreateWindowsShortcut(StartMenuShortcutPath, chatExePath, workDir, description);
                RegisterOsInstalledAppListing(chatExePath, activeModelLabel);
            }
            else
            {
                TryDeleteFile(StartMenuShortcutPath);
                RemoveOsInstalledAppListing();
            }

            if (installDesktopShortcut)
            {
                CreateWindowsShortcut(DesktopShortcutPath, chatExePath, workDir, description);
            }
            else
            {
                TryDeleteFile(DesktopShortcutPath);
            }
        }

        public static void RemoveChatAppShortcutsAndRegistration()
        {
            TryDeleteFile(StartMenuShortcutPath);
            TryDeleteFile(DesktopShortcutPath);
            RemoveOsInstalledAppListing();
        }

        private static void RegisterOsInstalledAppListing(string chatExePath, string modelTag)
        {
            if (!OperatingSystem.IsWindows()) return;
            try
            {
                string coatExe = Path.Combine(AppContext.BaseDirectory, "minKCoat.exe");
                string uninstallCmd = File.Exists(coatExe)
                    ? $"\"{coatExe}\" --uninstall-chat-shortcuts"
                    : $"cmd.exe /c del \"{StartMenuShortcutPath}\" \"{DesktopShortcutPath}\"";

                using var key = Registry.CurrentUser.CreateSubKey(UninstallSubKey);
                if (key == null) return;

                key.SetValue("DisplayName", "minK Chat (Local AI Assistant)", RegistryValueKind.String);
                key.SetValue("DisplayVersion", "1.2.0", RegistryValueKind.String);
                key.SetValue("Publisher", "minK", RegistryValueKind.String);
                key.SetValue("DisplayIcon", $"{chatExePath},0", RegistryValueKind.String);
                key.SetValue("InstallLocation", Path.GetDirectoryName(chatExePath) ?? "", RegistryValueKind.String);
                key.SetValue("UninstallString", uninstallCmd, RegistryValueKind.String);
                key.SetValue("Comments", $"Local coding assistant powered by {modelTag}", RegistryValueKind.String);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            catch
            {
            }
        }

        private static void RemoveOsInstalledAppListing()
        {
            if (!OperatingSystem.IsWindows()) return;
            try
            {
                Registry.CurrentUser.DeleteSubKeyTree(UninstallSubKey, throwOnMissingSubKey: false);
            }
            catch
            {
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }

        private static void CreateWindowsShortcut(string lnkPath, string targetExe, string workingDir, string description)
        {
            string? dir = Path.GetDirectoryName(lnkPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var link = (IShellLinkW)new ShellLinkCoClass();
            link.SetPath(targetExe);
            link.SetWorkingDirectory(workingDir);
            link.SetDescription(description);
            link.SetIconLocation(targetExe, 0);

            var file = (IPersistFile)link;
            file.Save(lnkPath, fRemember: false);
        }

        [ComImport]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLinkCoClass
        {
        }

        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotkey(out short pwHotkey);
            void SetHotkey(short wHotkey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
            void Resolve(IntPtr hwnd, int fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }
    }
}

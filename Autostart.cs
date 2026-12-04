using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace AppTabSwitcher;

public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AppTabSwitcher";

    public static string ExePath
    {
        get
        {
            var current = Environment.ProcessPath
                          ?? Process.GetCurrentProcess().MainModule?.FileName
                          ?? Path.Combine(AppContext.BaseDirectory, "AppTabSwitcher.exe");
            current = Path.GetFullPath(current);
            return FindPublishExe(current) ?? current;
        }
    }

    private static string? FindPublishExe(string currentExe)
    {
        var dir = Path.GetDirectoryName(currentExe);
        if (dir != null &&
            Path.GetFileName(dir).Equals("publish", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(currentExe))
            return currentExe;

        var walk = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && walk != null; i++, walk = walk.Parent)
        {
            var candidate = Path.Combine(walk.FullName, "publish", "AppTabSwitcher.exe");
            if (File.Exists(candidate))
                return Path.GetFullPath(candidate);
        }
        return null;
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return !string.IsNullOrWhiteSpace(key?.GetValue(ValueName) as string);
        }
        catch { return false; }
    }

    public static void EnsureEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                        ?? Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, "\"" + ExePath + "\"");
    }

    public static void Disable()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch { /* ignore */ }
    }
}

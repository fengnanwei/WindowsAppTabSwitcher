using System.Diagnostics;
using System.IO;

namespace AppTabSwitcher;

public static class KeepAlive
{
    public const string MutexName = @"Local\AppTabSwitcher_SingleInstance";
    public const string TaskName = "AppTabSwitcherKeepAlive";

    private static Mutex? _mutex;

    public static string MarkerDir => AppConfig.DirPath;
    public static string RespawnOnPath => Path.Combine(MarkerDir, "respawn.on");
    public static string UserQuitPath => Path.Combine(MarkerDir, "user_quit");
    public static string ProbeScriptPath => Path.Combine(MarkerDir, "keepalive.vbs");

    public static bool TryAcquireMutex()
    {
        _mutex = new Mutex(true, MutexName, out var created);
        if (created) return true;
        try { _mutex.Dispose(); } catch { }
        _mutex = null;
        return false;
    }

    public static void ReleaseMutex()
    {
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); } catch { }
        _mutex = null;
    }

    public static void ClearUserQuit()
    {
        try { if (File.Exists(UserQuitPath)) File.Delete(UserQuitPath); } catch { }
    }

    public static void MarkUserQuit()
    {
        try
        {
            Directory.CreateDirectory(MarkerDir);
            File.WriteAllText(UserQuitPath, DateTime.Now.ToString("o"));
        }
        catch { /* ignore */ }
    }

    public static void Apply(bool enabled)
    {
        Directory.CreateDirectory(MarkerDir);
        WriteProbeScript();
        if (enabled)
        {
            try { File.WriteAllText(RespawnOnPath, "1"); } catch { }
            InstallTask();
        }
        else
        {
            try { if (File.Exists(RespawnOnPath)) File.Delete(RespawnOnPath); } catch { }
            UninstallTask();
        }
    }

    public static bool IsEnabled() => File.Exists(RespawnOnPath);

    private static void WriteProbeScript()
    {
        var exe = Autostart.ExePath.Replace("\"", "");
        var vbs =
            "Set sh = CreateObject(\"WScript.Shell\")\r\n" +
            "Set fso = CreateObject(\"Scripting.FileSystemObject\")\r\n" +
            "dir = sh.ExpandEnvironmentStrings(\"%APPDATA%\") & \"\\AppTabSwitcher\"\r\n" +
            "If fso.FileExists(dir & \"\\user_quit\") Then WScript.Quit 0\r\n" +
            "If Not fso.FileExists(dir & \"\\respawn.on\") Then WScript.Quit 0\r\n" +
            "Set procs = GetObject(\"winmgmts:\").ExecQuery(\"Select ProcessId from Win32_Process Where Name='AppTabSwitcher.exe'\")\r\n" +
            "If procs.Count > 0 Then WScript.Quit 0\r\n" +
            "sh.Run \"\"\"" + exe + "\"\"\", 1, False\r\n";
        File.WriteAllText(ProbeScriptPath, vbs);
    }

    private static void InstallTask() =>
        RunSchtasks($"/Create /TN \"{TaskName}\" /TR \"{ProbeScriptPath}\" /SC MINUTE /MO 1 /F /RL LIMITED");

    private static void UninstallTask() =>
        RunSchtasks($"/Delete /TN \"{TaskName}\" /F");

    private static void RunSchtasks(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            p?.WaitForExit(10000);
        }
        catch { /* ignore */ }
    }
}

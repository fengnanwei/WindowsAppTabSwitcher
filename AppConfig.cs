using System.IO;
using System.Text.Json;

namespace AppTabSwitcher;

public sealed class AppConfig
{
    public bool AutoRespawn { get; set; } = true;
    public bool HookEnabled { get; set; } = true;

    /// <summary>要隐藏的 exe 全路径（忽略大小写）。</summary>
    public List<string> HiddenExePaths { get; set; } = new();

    public static string DirPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AppTabSwitcher");

    public static string ConfigPath => Path.Combine(DirPath, "config.json");

    public static AppConfig Load()
    {
        try
        {
            Directory.CreateDirectory(DirPath);
            if (File.Exists(ConfigPath))
            {
                var json = File.ReadAllText(ConfigPath);
                return JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
            }
        }
        catch { /* ignore */ }
        var cfg = new AppConfig();
        cfg.Save();
        return cfg;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DirPath);
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigPath, json);
        }
        catch { /* ignore */ }
    }

    public bool IsHidden(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath) || HiddenExePaths.Count == 0) return false;
        return HiddenExePaths.Any(h =>
            string.Equals(h, exePath, StringComparison.OrdinalIgnoreCase));
    }

    public void HideExe(string exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return;
        if (IsHidden(exePath)) return;
        HiddenExePaths.Add(exePath);
        Save();
    }

    public void UnhideExe(string exePath)
    {
        HiddenExePaths.RemoveAll(h =>
            string.Equals(h, exePath, StringComparison.OrdinalIgnoreCase));
        Save();
    }
}

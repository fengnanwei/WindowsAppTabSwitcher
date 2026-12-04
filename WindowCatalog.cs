using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AppTabSwitcher;

public sealed class WindowItem
{
    public IntPtr Hwnd { get; init; }
    public string Title { get; init; } = "";
}

public sealed class AppItem
{
    public string Key { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string? ExePath { get; init; }
    public ImageSource? Icon { get; set; }
    public List<WindowItem> Windows { get; } = new();
    public IntPtr LastHwnd => Windows.Count > 0 ? Windows[0].Hwnd : IntPtr.Zero;
}

public static class WindowCatalog
{
    private static readonly ConcurrentDictionary<int, (string name, string? path)> PidMeta = new();
    private static readonly ConcurrentDictionary<string, ImageSource?> IconCache =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> IconLoading =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly object SnapshotGate = new();
    private static List<AppItem>? _snapshot;
    private static IntPtr _snapshotExclude;
    private static long _snapshotTicks;

    public static List<AppItem> Capture(IntPtr excludeHwnd, AppConfig? cfg = null, bool loadIcons = true)
    {
        var ordered = EnumTopWindows(excludeHwnd);
        var apps = BuildApps(ordered, cfg, loadIcons);

        lock (SnapshotGate)
        {
            _snapshot = CloneApps(apps);
            _snapshotExclude = excludeHwnd;
            _snapshotTicks = Environment.TickCount64;
        }

        return apps;
    }

    /// <summary>尽量用新鲜快照；过期或不匹配则现场 Capture（默认不抽新图标，先用缓存）。</summary>
    public static List<AppItem> CaptureFast(IntPtr excludeHwnd, AppConfig? cfg = null, int maxAgeMs = 600)
    {
        lock (SnapshotGate)
        {
            if (_snapshot != null &&
                _snapshotExclude == excludeHwnd &&
                Environment.TickCount64 - _snapshotTicks <= maxAgeMs)
            {
                return CloneApps(_snapshot);
            }
        }

        return Capture(excludeHwnd, cfg, loadIcons: false);
    }

    /// <summary>预热快照，并最多补 maxIcons 个缺失图标（建议在 UI 线程调用）。</summary>
    public static void WarmStep(IntPtr excludeHwnd, AppConfig? cfg = null, int maxIcons = 4)
    {
        try
        {
            var apps = Capture(excludeHwnd, cfg, loadIcons: false);
            var n = 0;
            foreach (var app in apps)
            {
                if (string.IsNullOrWhiteSpace(app.ExePath)) continue;
                if (IconCache.ContainsKey(app.ExePath!)) continue;
                EnsureIconCached(app.ExePath!);
                if (++n >= maxIcons) break;
            }
        }
        catch { /* ignore warm failures */ }
    }

    public static ImageSource? TryGetCachedIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return IconCache.TryGetValue(path, out var icon) ? icon : null;
    }

    public static void EnsureIconCached(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        if (IconCache.ContainsKey(path)) return;
        if (!IconLoading.TryAdd(path, 0)) return;
        try
        {
            var icon = ExtractIcon(path);
            IconCache[path] = icon;
        }
        catch
        {
            IconCache.TryAdd(path, null);
        }
        finally
        {
            IconLoading.TryRemove(path, out _);
        }
    }

    public static bool Activate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return false;

        try
        {
            uint oldTimeout = 0;
            var gotTimeout = Native.SystemParametersInfo(Native.SpiGetForegroundLockTimeout, 0, ref oldTimeout, 0);
            uint zero = 0;
            if (gotTimeout)
                Native.SystemParametersInfo(Native.SpiSetForegroundLockTimeout, 0, ref zero, 0);

            try
            {
                Native.LockSetForegroundWindow(Native.LsfwUnlock);
                Native.AllowSetForegroundWindow(-1);

                var targetTid = Native.GetWindowThreadProcessId(hwnd, out var targetPid);
                var fg = Native.GetForegroundWindow();
                var fgTid = Native.GetWindowThreadProcessId(fg, out _);
                var curTid = Native.GetCurrentThreadId();

                var attachedFg = false;
                var attachedTarget = false;
                if (fgTid != 0 && fgTid != curTid)
                    attachedFg = Native.AttachThreadInput(curTid, fgTid, true);
                if (targetTid != 0 && targetTid != curTid && targetTid != fgTid)
                    attachedTarget = Native.AttachThreadInput(curTid, targetTid, true);

                try
                {
                    if (Native.IsIconic(hwnd))
                        Native.ShowWindow(hwnd, Native.SwRestore);

                    Native.BringWindowToTop(hwnd);
                    Native.SetWindowPos(hwnd, (IntPtr)Native.HwndTop, 0, 0, 0, 0,
                        Native.SwpNomove | Native.SwpNosize);
                    Native.SetForegroundWindow(hwnd);
                    Native.SwitchToThisWindow(hwnd, true);
                }
                finally
                {
                    if (attachedTarget) Native.AttachThreadInput(curTid, targetTid, false);
                    if (attachedFg) Native.AttachThreadInput(curTid, fgTid, false);
                }

                if (Native.GetForegroundWindow() != hwnd && targetPid != 0)
                {
                    Native.AllowSetForegroundWindow((int)targetPid);
                    Native.SetForegroundWindow(hwnd);
                    Native.BringWindowToTop(hwnd);
                }
            }
            finally
            {
                if (gotTimeout)
                    Native.SystemParametersInfo(Native.SpiSetForegroundLockTimeout, 0, ref oldTimeout, 0);
            }

            return Native.GetForegroundWindow() == hwnd;
        }
        catch
        {
            return false;
        }
    }

    private static List<(IntPtr hwnd, uint pid, string title)> EnumTopWindows(IntPtr excludeHwnd)
    {
        var shell = Native.GetShellWindow();
        var ordered = new List<(IntPtr hwnd, uint pid, string title)>();

        Native.EnumWindows((hwnd, _) =>
        {
            if (hwnd == excludeHwnd || hwnd == shell) return true;
            if (!Native.IsWindowVisible(hwnd)) return true;
            if (Native.IsCloaked(hwnd)) return true;
            if (Native.GetWindow(hwnd, Native.GwOwner) != IntPtr.Zero) return true;

            var ex = Native.GetWindowLong(hwnd, Native.GwlExStyle);
            var tool = (ex & Native.WsExToolWindow) != 0;
            var appWin = (ex & Native.WsExAppWindow) != 0;
            if (tool && !appWin) return true;

            var len = Native.GetWindowTextLength(hwnd);
            if (len <= 0) return true;
            var sb = new StringBuilder(len + 1);
            Native.GetWindowText(hwnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(title)) return true;

            Native.GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0) return true;

            ordered.Add((hwnd, pid, title));
            return true;
        }, IntPtr.Zero);

        return ordered;
    }

    private static List<AppItem> BuildApps(
        List<(IntPtr hwnd, uint pid, string title)> ordered,
        AppConfig? cfg,
        bool loadIcons)
    {
        var apps = new List<AppItem>();
        var index = new Dictionary<string, AppItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hwnd, pid, title) in ordered)
        {
            var meta = ResolveProcessMeta((int)pid);
            if (meta.path != null &&
                meta.path.EndsWith("AppTabSwitcher.exe", StringComparison.OrdinalIgnoreCase))
                continue;

            if (cfg != null && cfg.IsHidden(meta.path))
                continue;

            var key = !string.IsNullOrWhiteSpace(meta.path)
                ? meta.path!
                : "pid:" + pid;

            if (!index.TryGetValue(key, out var app))
            {
                ImageSource? icon = null;
                if (!string.IsNullOrWhiteSpace(meta.path) &&
                    IconCache.TryGetValue(meta.path!, out var cached))
                    icon = cached;
                else if (loadIcons && !string.IsNullOrWhiteSpace(meta.path))
                {
                    EnsureIconCached(meta.path!);
                    IconCache.TryGetValue(meta.path!, out icon);
                }

                app = new AppItem
                {
                    Key = key,
                    DisplayName = ShortName(meta.name),
                    ExePath = meta.path,
                    Icon = icon
                };
                index[key] = app;
                apps.Add(app);
            }

            app.Windows.Add(new WindowItem { Hwnd = hwnd, Title = title });
        }

        return apps;
    }

    private static List<AppItem> CloneApps(List<AppItem> source)
    {
        var list = new List<AppItem>(source.Count);
        foreach (var a in source)
        {
            var copy = new AppItem
            {
                Key = a.Key,
                DisplayName = a.DisplayName,
                ExePath = a.ExePath,
                Icon = a.Icon ?? TryGetCachedIcon(a.ExePath)
            };
            copy.Windows.AddRange(a.Windows);
            list.Add(copy);
        }
        return list;
    }

    private static string ShortName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        name = name.Trim();
        foreach (var suffix in new[] { " - Personal", " Application", " App" })
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                name = name[..^suffix.Length].Trim();
        }
        return name.Length <= 30 ? name : name[..29] + "…";
    }

    private static (string name, string? path) ResolveProcessMeta(int pid)
    {
        string? path = QueryProcessPath(pid);
        if (PidMeta.TryGetValue(pid, out var cached) &&
            string.Equals(cached.path, path, StringComparison.OrdinalIgnoreCase))
            return (cached.name, cached.path);

        var name = Path.GetFileNameWithoutExtension(path) ?? "unknown";
        try
        {
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            {
                var vi = FileVersionInfo.GetVersionInfo(path);
                if (!string.IsNullOrWhiteSpace(vi.FileDescription))
                    name = vi.FileDescription!;
                else if (!string.IsNullOrWhiteSpace(vi.ProductName))
                    name = vi.ProductName!;
            }
            else
            {
                try { name = Process.GetProcessById(pid).ProcessName; } catch { /* ignore */ }
            }
        }
        catch { /* ignore */ }

        PidMeta[pid] = (name, path);
        return (name, path);
    }

    private static string? QueryProcessPath(int pid)
    {
        var h = Native.OpenProcess(Native.ProcessQueryLimitedInformation, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            if (!Native.QueryFullProcessImageName(h, 0, sb, ref size))
                return null;
            return sb.ToString();
        }
        catch { return null; }
        finally { Native.CloseHandle(h); }
    }

    private static ImageSource? ExtractIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        var clean = FromDefExtract(path, 256) ?? FromPrivateExtract(path, 256)
                    ?? FromDefExtract(path, 128) ?? FromPrivateExtract(path, 128);
        if (clean != null) return clean;

        var jumbo = FromShellImageList(path, Native.ShilJumbo);
        if (jumbo != null) return jumbo;
        var xl = FromShellImageList(path, Native.ShilExtralarge);
        if (xl != null) return xl;

        try
        {
            using var ico = Icon.ExtractAssociatedIcon(path);
            return ico == null ? null : FromHIcon(ico.Handle);
        }
        catch
        {
            return null;
        }
    }

    private static ImageSource? FromDefExtract(string path, int size)
    {
        try
        {
            var packed = ((uint)size << 16) | (uint)size;
            var hr = Native.SHDefExtractIcon(path, 0, 0, out var large, IntPtr.Zero, packed);
            if (hr != 0 || large == IntPtr.Zero) return null;
            try { return FromHIcon(large); }
            finally { Native.DestroyIcon(large); }
        }
        catch { return null; }
    }

    private static ImageSource? FromShellImageList(string path, int shil)
    {
        try
        {
            var shfi = new Native.ShFileInfo();
            var hr = Native.SHGetFileInfo(path, 0, ref shfi, (uint)Marshal.SizeOf<Native.ShFileInfo>(), Native.ShgfiSysiconindex);
            if (hr == IntPtr.Zero) return null;

            var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950");
            if (Native.SHGetImageList(shil, ref iid, out var list) != 0 || list == null)
                return null;

            if (list.GetIcon(shfi.iIcon, Native.IldImage | Native.IldTransparent, out var hIcon) != 0
                || hIcon == IntPtr.Zero)
                return null;

            try { return FromHIcon(hIcon); }
            finally { Native.DestroyIcon(hIcon); }
        }
        catch { return null; }
    }

    private static ImageSource? FromPrivateExtract(string path, int size)
    {
        try
        {
            var icons = new IntPtr[1];
            var count = Native.PrivateExtractIcons(path, 0, size, size, icons, null, 1, 0);
            if (count <= 0 || icons[0] == IntPtr.Zero) return null;
            try { return FromHIcon(icons[0]); }
            finally { Native.DestroyIcon(icons[0]); }
        }
        catch { return null; }
    }

    private static ImageSource? FromHIcon(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        var src = Imaging.CreateBitmapSourceFromHIcon(
            hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }
}

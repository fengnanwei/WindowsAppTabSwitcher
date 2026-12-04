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
    private static readonly Dictionary<string, (string name, string? path, ImageSource? icon)> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static List<AppItem> Capture(IntPtr excludeHwnd, AppConfig? cfg = null)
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

        var apps = new List<AppItem>();
        var index = new Dictionary<string, AppItem>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hwnd, pid, title) in ordered)
        {
            var meta = ResolveProcess((int)pid);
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
                app = new AppItem
                {
                    Key = key,
                    DisplayName = ShortName(meta.name),
                    ExePath = meta.path,
                    Icon = meta.icon
                };
                index[key] = app;
                apps.Add(app);
            }

            app.Windows.Add(new WindowItem { Hwnd = hwnd, Title = title });
        }

        return apps;
    }

    public static bool Activate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd)) return false;

        try
        {
            // 临时取消前台锁；不要模拟 Alt（很多全屏 App 遇到 Alt 会退出全屏）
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
                    // 仅最小化时 Restore；已最大化/全屏绝不要 ShowWindow(SW_RESTORE/SW_SHOW)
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

            var ok = Native.GetForegroundWindow() == hwnd;
            try
            {
                File.AppendAllText(
                    Path.Combine(AppConfig.DirPath, "app.log"),
                    DateTime.Now.ToString("s") +
                    $" activate hwnd=0x{hwnd.ToInt64():X} fg=0x{Native.GetForegroundWindow().ToInt64():X} zoomed={Native.IsZoomed(hwnd)} iconic={Native.IsIconic(hwnd)} ok={ok}\n");
            }
            catch { /* ignore */ }
            return ok;
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(
                    Path.Combine(AppConfig.DirPath, "app.log"),
                    DateTime.Now.ToString("s") + " activate-ex: " + ex.Message + "\n");
            }
            catch { /* ignore */ }
            return false;
        }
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
        return name.Length <= 14 ? name : name[..13] + "…";
    }

    private static (string name, string? path, ImageSource? icon) ResolveProcess(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            string? path = null;
            try { path = p.MainModule?.FileName; } catch { /* access */ }

            if (!string.IsNullOrWhiteSpace(path) &&
                Cache.TryGetValue(path, out var cached))
                return cached;

            var name = p.ProcessName;
            try
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    var vi = FileVersionInfo.GetVersionInfo(path);
                    if (!string.IsNullOrWhiteSpace(vi.FileDescription))
                        name = vi.FileDescription!;
                    else if (!string.IsNullOrWhiteSpace(vi.ProductName))
                        name = vi.ProductName!;
                }
            }
            catch { /* ignore */ }

            var icon = ExtractIcon(path);
            var result = (name, path, icon);
            if (!string.IsNullOrWhiteSpace(path))
                Cache[path!] = result;
            return result;
        }
        catch
        {
            return ("unknown", null, null);
        }
    }

    private static ImageSource? ExtractIcon(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;

        // 优先从文件抽「净图标」（无 Shell 盾牌/锁叠加）
        var clean = FromDefExtract(path, 256) ?? FromPrivateExtract(path, 256)
                    ?? FromDefExtract(path, 128) ?? FromPrivateExtract(path, 128);
        if (clean != null) return clean;

        // 再退回 Shell 图（可能带叠加，尽量用 ILD_IMAGE）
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
            // nIconSize: 高字=大图标边长，低字=小图标边长
            var packed = ((uint)size << 16) | (uint)size;
            var hr = Native.SHDefExtractIcon(path, 0, 0, out var large, IntPtr.Zero, packed);
            if (hr != 0 || large == IntPtr.Zero) return null;
            try { return FromHIcon(large); }
            finally { Native.DestroyIcon(large); }
        }
        catch
        {
            return null;
        }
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

            // ILD_IMAGE：只要图像，不要快捷方式/盾牌叠加
            if (list.GetIcon(shfi.iIcon, Native.IldImage | Native.IldTransparent, out var hIcon) != 0
                || hIcon == IntPtr.Zero)
                return null;

            try { return FromHIcon(hIcon); }
            finally { Native.DestroyIcon(hIcon); }
        }
        catch
        {
            return null;
        }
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
        catch
        {
            return null;
        }
    }

    /// <summary>HICON → BitmapSource，保留 alpha；不做二次 GDI 缩放。</summary>
    private static ImageSource? FromHIcon(IntPtr hIcon)
    {
        if (hIcon == IntPtr.Zero) return null;
        var src = Imaging.CreateBitmapSourceFromHIcon(
            hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        src.Freeze();
        return src;
    }
}

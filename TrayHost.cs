using System.Drawing;
using System.IO;
using Forms = System.Windows.Forms;

namespace AppTabSwitcher;

public sealed class TrayHost : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Icon _trayIcon;
    private readonly AppConfig _cfg;
    private readonly Action<bool> _setHook;
    private readonly Action _quit;
    private readonly Forms.ToolStripMenuItem _hiddenRoot;

    public TrayHost(AppConfig cfg, Action<bool> setHook, Action quit)
    {
        _cfg = cfg;
        _setHook = setHook;
        _quit = quit;
        _trayIcon = LoadTrayIcon();

        var menu = new Forms.ContextMenuStrip();
        menu.Opening += (_, _) => RebuildHiddenMenu();

        var hookItem = new Forms.ToolStripMenuItem("启用 Alt+Tab 接管") { Checked = cfg.HookEnabled, CheckOnClick = true };
        hookItem.CheckedChanged += (_, _) =>
        {
            _cfg.HookEnabled = hookItem.Checked;
            _cfg.Save();
            _setHook(hookItem.Checked);
        };

        var autoItem = new Forms.ToolStripMenuItem("开机自启") { Checked = Autostart.IsEnabled(), CheckOnClick = true };
        autoItem.CheckedChanged += (_, _) =>
        {
            if (autoItem.Checked) Autostart.EnsureEnabled();
            else Autostart.Disable();
        };

        var keepItem = new Forms.ToolStripMenuItem("防杀复活") { Checked = cfg.AutoRespawn, CheckOnClick = true };
        keepItem.CheckedChanged += (_, _) =>
        {
            _cfg.AutoRespawn = keepItem.Checked;
            _cfg.Save();
            KeepAlive.Apply(keepItem.Checked);
        };

        _hiddenRoot = new Forms.ToolStripMenuItem("已隐藏的 App");

        var quitItem = new Forms.ToolStripMenuItem("退出");
        quitItem.Click += (_, _) => _quit();

        menu.Items.Add(hookItem);
        menu.Items.Add(autoItem);
        menu.Items.Add(keepItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(_hiddenRoot);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(quitItem);

        _icon = new Forms.NotifyIcon
        {
            Text = "App Tab Switcher",
            Visible = true,
            ContextMenuStrip = menu,
            Icon = _trayIcon
        };

        RebuildHiddenMenu();
    }

    private static Icon LoadTrayIcon()
    {
        foreach (var name in new[] { "app.ico", Path.Combine("Assets", "app.ico") })
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            if (File.Exists(path))
                return new Icon(path);
        }
        return (Icon)SystemIcons.Application.Clone();
    }

    private void RebuildHiddenMenu()
    {
        _hiddenRoot.DropDownItems.Clear();
        if (_cfg.HiddenExePaths.Count == 0)
        {
            _hiddenRoot.DropDownItems.Add(new Forms.ToolStripMenuItem("（空，切换器里右键可隐藏）") { Enabled = false });
            return;
        }

        foreach (var path in _cfg.HiddenExePaths.ToList())
        {
            var label = Path.GetFileNameWithoutExtension(path);
            if (string.IsNullOrWhiteSpace(label)) label = path;
            var item = new Forms.ToolStripMenuItem($"取消隐藏：{label}") { ToolTipText = path };
            var captured = path;
            item.Click += (_, _) =>
            {
                _cfg.UnhideExe(captured);
                RebuildHiddenMenu();
            };
            _hiddenRoot.DropDownItems.Add(item);
        }

        _hiddenRoot.DropDownItems.Add(new Forms.ToolStripSeparator());
        var clear = new Forms.ToolStripMenuItem("全部取消隐藏");
        clear.Click += (_, _) =>
        {
            _cfg.HiddenExePaths.Clear();
            _cfg.Save();
            RebuildHiddenMenu();
        };
        _hiddenRoot.DropDownItems.Add(clear);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _trayIcon.Dispose();
    }
}

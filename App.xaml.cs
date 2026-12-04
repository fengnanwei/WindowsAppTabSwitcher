using System.Windows;
using System.Windows.Threading;
using MessageBox = System.Windows.MessageBox;

namespace AppTabSwitcher;

public partial class App : System.Windows.Application
{
    private AppConfig _cfg = null!;
    private KeyboardHook? _hook;
    private MouseWheelHook? _wheel;
    private SwitcherWindow? _switcher;
    private TrayHost? _tray;
    private DispatcherTimer? _prefetch;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += (_, args) =>
        {
            Log("DispatcherUnhandledException: " + args.Exception);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log("UnhandledException: " + args.ExceptionObject);

        if (!KeepAlive.TryAcquireMutex())
        {
            MessageBox.Show("AppTabSwitcher 已在运行。", "AppTabSwitcher",
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        KeepAlive.ClearUserQuit();
        _cfg = AppConfig.Load();

        try { Autostart.EnsureEnabled(); } catch (Exception ex) { Log("Autostart: " + ex.Message); }
        try { KeepAlive.Apply(_cfg.AutoRespawn); } catch (Exception ex) { Log("KeepAlive: " + ex.Message); }

        _switcher = new SwitcherWindow();
        _switcher.SetConfig(_cfg);
        _switcher.Hide();
        // 预创建 HWND，避免第一次 Alt+Tab 才 EnsureHandle
        _ = _switcher.GetHwnd();
        _switcher.Opened += () => _wheel?.Install();
        _switcher.ClosedUi += () => _wheel?.Uninstall();

        _hook = new KeyboardHook(Dispatcher);
        WireHook(_hook);
        _wheel = new MouseWheelHook(Dispatcher);
        _wheel.Wheel += delta => SafeUi(() => _switcher?.Cycle(delta));

        if (_cfg.HookEnabled)
        {
            try { _hook.Install(); }
            catch (Exception ex)
            {
                MessageBox.Show("键盘钩子安装失败：\n" + ex.Message, "AppTabSwitcher",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        _tray = new TrayHost(_cfg, SetHookEnabled, QuitFromTray);
        StartPrefetch();
        Log("started pid=" + Environment.ProcessId);
    }

    private void StartPrefetch()
    {
        _prefetch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(480) };
        _prefetch.Tick += (_, _) =>
        {
            if (_switcher == null || _switcher.IsOpen) return;
            try
            {
                var hwnd = _switcher.GetHwnd();
                WindowCatalog.WarmStep(hwnd, _cfg, maxIcons: 3);
            }
            catch (Exception ex) { Log("prefetch: " + ex.Message); }
        };
        _prefetch.Start();
        // 启动后立刻预热一轮
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                if (_switcher == null) return;
                WindowCatalog.WarmStep(_switcher.GetHwnd(), _cfg, maxIcons: 8);
            }
            catch { /* ignore */ }
        }, DispatcherPriority.ApplicationIdle);
    }

    private static void Log(string msg)
    {
        try
        {
            var dir = AppConfig.DirPath;
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.AppendAllText(
                System.IO.Path.Combine(dir, "app.log"),
                DateTime.Now.ToString("s") + " " + msg + Environment.NewLine);
        }
        catch { /* ignore */ }
    }

    private void WireHook(KeyboardHook hook)
    {
        hook.OpenForward += () => SafeUi(() => _switcher?.Open(backward: false));
        hook.OpenBackward += () => SafeUi(() => _switcher?.Open(backward: true));
        hook.CycleNext += () => SafeUi(() => _switcher?.Cycle(+1));
        hook.CyclePrev += () => SafeUi(() => _switcher?.Cycle(-1));
        hook.Move += (dx, dy) => SafeUi(() => _switcher?.Move(dx, dy));
        hook.ExpandWindows += () => SafeUi(() => _switcher?.OnExpandOnly());
        hook.ConfirmSelect += () => SafeUi(() =>
        {
            _switcher?.OnConfirmKey();
            _hook?.MarkClosed();
        });
        hook.Cancel += () => SafeUi(() =>
        {
            _switcher?.Cancel();
            _hook?.MarkClosed();
        });
        hook.AltReleased += () => SafeUi(() =>
        {
            _switcher?.Confirm();
            _hook?.MarkClosed();
        });
    }

    private static void SafeUi(Action action)
    {
        try { action(); }
        catch (Exception ex) { Log("UI: " + ex); }
    }

    private void SetHookEnabled(bool enabled)
    {
        if (_hook == null) return;
        if (enabled)
        {
            try { _hook.Install(); }
            catch (Exception ex)
            {
                MessageBox.Show("键盘钩子安装失败：\n" + ex.Message, "AppTabSwitcher",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        else
        {
            _hook.Uninstall();
            _wheel?.Uninstall();
            _switcher?.Cancel();
        }
    }

    private void QuitFromTray()
    {
        KeepAlive.MarkUserQuit();
        KeepAlive.Apply(false);
        _cfg.AutoRespawn = false;
        _cfg.Save();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _prefetch?.Stop();
        _wheel?.Dispose();
        _hook?.Dispose();
        _tray?.Dispose();
        _switcher?.Close();
        KeepAlive.ReleaseMutex();
        base.OnExit(e);
    }
}

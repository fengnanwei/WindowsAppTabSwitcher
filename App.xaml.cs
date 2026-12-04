using System.Windows;
using MessageBox = System.Windows.MessageBox;

namespace AppTabSwitcher;

public partial class App : System.Windows.Application
{
    private AppConfig _cfg = null!;
    private KeyboardHook? _hook;
    private SwitcherWindow? _switcher;
    private TrayHost? _tray;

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
        // Keep a hidden reference so WPF doesn't GC the window
        _switcher.Hide();

        _hook = new KeyboardHook(Dispatcher);
        WireHook(_hook);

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
        Log("started pid=" + Environment.ProcessId);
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
        _hook?.Dispose();
        _tray?.Dispose();
        _switcher?.Close();
        KeepAlive.ReleaseMutex();
        base.OnExit(e);
    }
}

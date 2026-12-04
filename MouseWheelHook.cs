using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace AppTabSwitcher;

/// <summary>切换器打开时拦截全局滚轮，用于循环 App。</summary>
public sealed class MouseWheelHook : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private Native.LowLevelKeyboardProc? _proc; // same signature: nCode,wParam,lParam
    private IntPtr _hook = IntPtr.Zero;

    public event Action<int>? Wheel; // +1 / -1

    public MouseWheelHook(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public bool IsInstalled => _hook != IntPtr.Zero;

    public void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = HookCallback;
        _hook = Native.SetWindowsHookEx(Native.WhMouseLl, _proc, IntPtr.Zero, 0);
    }

    public void Uninstall()
    {
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam.ToInt32() == Native.WmMouseWheel)
        {
            // MSLLHOOKSTRUCT.mouseData at offset 8 (x,y = 8 bytes, then mouseData)
            var mouseData = Marshal.ReadInt32(lParam, 8);
            var delta = (short)((mouseData >> 16) & 0xFFFF);
            var step = delta > 0 ? -1 : +1; // 上滚=上一个，下滚=下一个
            try { _dispatcher.BeginInvoke(() => Wheel?.Invoke(step), DispatcherPriority.Send); }
            catch { /* shutting down */ }
            return (IntPtr)1; // swallow so underlying window doesn't scroll
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose() => Uninstall();
}

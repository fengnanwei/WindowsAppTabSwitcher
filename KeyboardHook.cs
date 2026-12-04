using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace AppTabSwitcher;

public sealed class KeyboardHook : IDisposable
{
    private readonly Dispatcher _dispatcher;
    private Native.LowLevelKeyboardProc? _proc;
    private IntPtr _hook = IntPtr.Zero;
    private bool _armed;

    public event Action? OpenForward;
    public event Action? OpenBackward;
    public event Action? CycleNext;
    public event Action? CyclePrev;
    public event Action<int, int>? Move; // dx, dy：方向键移动
    public event Action? ExpandWindows; // Space
    public event Action? ConfirmSelect; // Enter
    public event Action? Cancel;
    public event Action? AltReleased;

    public KeyboardHook(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public void Install()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = HookCallback;
        _hook = Native.SetWindowsHookEx(Native.WhKeyboardLl, _proc, IntPtr.Zero, 0);
        if (_hook == IntPtr.Zero)
            throw new InvalidOperationException("SetWindowsHookEx failed: " + Marshal.GetLastWin32Error());
    }

    public void Uninstall()
    {
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _armed = false;
    }

    public void MarkClosed() => _armed = false;

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var msg = wParam.ToInt32();
            var info = Marshal.PtrToStructure<Native.KbdLlHookStruct>(lParam);
            var vk = info.VkCode;
            var isDown = msg is Native.WmKeyDown or Native.WmSysKeyDown;
            var isUp = msg is Native.WmKeyUp or Native.WmSysKeyUp;
            var altDown = Native.IsAltDown() || (info.Flags & (int)Native.LlKhfAltDown) != 0;

            if (isUp && (vk == Native.VkMenu || vk is 0xA4 or 0xA5) && _armed)
            {
                _armed = false;
                Post(() => AltReleased?.Invoke());
            }

            if (!_armed)
            {
                if (isDown && vk == Native.VkTab && altDown)
                {
                    _armed = true;
                    var back = Native.IsShiftDown();
                    Post(() =>
                    {
                        if (back) OpenBackward?.Invoke();
                        else OpenForward?.Invoke();
                    });
                    return (IntPtr)1;
                }
            }
            else if (isDown)
            {
                if (vk == Native.VkTab)
                {
                    var back = Native.IsShiftDown();
                    Post(() =>
                    {
                        if (back) CyclePrev?.Invoke();
                        else CycleNext?.Invoke();
                    });
                    return (IntPtr)1;
                }
                if (vk == Native.VkLeft)
                {
                    Post(() => Move?.Invoke(-1, 0));
                    return (IntPtr)1;
                }
                if (vk == Native.VkRight)
                {
                    Post(() => Move?.Invoke(+1, 0));
                    return (IntPtr)1;
                }
                if (vk == Native.VkUp)
                {
                    Post(() => Move?.Invoke(0, -1));
                    return (IntPtr)1;
                }
                if (vk == Native.VkDown)
                {
                    Post(() => Move?.Invoke(0, +1));
                    return (IntPtr)1;
                }
                if (vk == Native.VkSpace)
                {
                    Post(() => ExpandWindows?.Invoke());
                    return (IntPtr)1;
                }
                if (vk == Native.VkReturn)
                {
                    Post(() => ConfirmSelect?.Invoke());
                    return (IntPtr)1;
                }
                if (vk == Native.VkEscape)
                {
                    _armed = false;
                    Post(() => Cancel?.Invoke());
                    return (IntPtr)1;
                }
                if (vk == Native.VkMenu || vk is 0xA4 or 0xA5)
                    return (IntPtr)1;
            }
        }

        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void Post(Action a)
    {
        try { _dispatcher.BeginInvoke(a, DispatcherPriority.Send); }
        catch { /* shutting down */ }
    }

    public void Dispose() => Uninstall();
}

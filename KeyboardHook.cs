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
            var vk = Marshal.ReadInt32(lParam, 0);       // KBDLLHOOKSTRUCT.VkCode 偏移 0
            var flags = Marshal.ReadInt32(lParam, 8);    // KBDLLHOOKSTRUCT.Flags 偏移 8
            var isDown = msg is Native.WmKeyDown or Native.WmSysKeyDown;
            var isUp = msg is Native.WmKeyUp or Native.WmSysKeyUp;

            // 关键优化 1：Alt 状态直接读 KBDLLHOOKSTRUCT.Flags 的 LLKHF_ALTDOWN 位，
            // 零 API 调用。原代码是 `IsAltDown() || flags`，短路求值让 GetAsyncKeyState
            // 在每次按键/抬起时都先执行一遍——打字每分钟 200 字符就是 400 次内核查询。
            var altDown = (flags & (int)Native.LlKhfAltDown) != 0;

            // 关键优化 2：用 Marshal.ReadInt32 按偏移直读，替代 PtrToStructure 整体反序列化。
            // 这个回调在每次按键/抬起都会执行，省掉结构体封送的开销。
            // KBDLLHOOKSTRUCT 布局：VkCode(0) ScanCode(4) Flags(8) Time(12) dwExtraInfo(16)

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
                    // Shift 只在真正要打开切换器时查一次（VK_SHIFT 已覆盖左右键，无需三次调用）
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

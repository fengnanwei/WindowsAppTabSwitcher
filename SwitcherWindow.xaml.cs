using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace AppTabSwitcher;

public partial class SwitcherWindow : Window
{
    private static readonly Brush SelectedBg = Solid(0x55, 0xFF, 0xFF, 0xFF);
    private static readonly Brush WinSelectedBg = Solid(0x40, 0xFF, 0xFF, 0xFF);

    private readonly ObservableCollection<AppVm> _apps = new();
    private readonly ObservableCollection<WinVm> _wins = new();
    private List<AppItem> _source = new();
    private AppConfig _cfg = new();
    private int _appIndex;
    private int _winIndex = -1;
    private bool _expanded;

    private static Brush Solid(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    public SwitcherWindow()
    {
        InitializeComponent();
        AppStrip.ItemsSource = _apps;
        WindowList.ItemsSource = _wins;
        SourceInitialized += (_, _) => MakeToolWindow();
    }

    public void SetConfig(AppConfig cfg) => _cfg = cfg;

    public bool IsOpen { get; private set; }

    public void Open(bool backward)
    {
        _source = WindowCatalog.Capture(new WindowInteropHelper(this).Handle, _cfg);
        if (_source.Count == 0)
        {
            HideUi();
            return;
        }

        _appIndex = backward
            ? (_source.Count - 1)
            : Math.Min(1, _source.Count - 1);
        if (_source.Count == 1) _appIndex = 0;
        _winIndex = -1;
        _expanded = false;
        RebuildAll();
        if (!IsVisible) Show();
        Dispatcher.InvokeAsync(CenterOnScreen, DispatcherPriority.Loaded);
        IsOpen = true;
    }

    public void Cycle(int delta)
    {
        if (!IsOpen || _source.Count == 0) return;
        if (_expanded)
        {
            MoveWindow(delta);
            return;
        }
        _appIndex = (_appIndex + delta + _source.Count) % _source.Count;
        RefreshAppSelection();
    }

    public void Move(int dx, int dy)
    {
        if (!IsOpen || _source.Count == 0) return;

        if (_expanded)
        {
            var step = dx != 0 ? dx : dy;
            if (step != 0) MoveWindow(step);
            return;
        }

        var cols = Math.Max(1, ColumnsPerRow());
        var next = _appIndex + dx + dy * cols;
        if (next < 0 || next >= _source.Count) return;
        _appIndex = next;
        RefreshAppSelection();
    }

    private void MoveWindow(int step)
    {
        var wins = _source[_appIndex].Windows;
        if (wins.Count == 0) return;
        _winIndex = (_winIndex + step + wins.Count) % wins.Count;
        RefreshWinSelection();
    }

    private int ColumnsPerRow()
    {
        // 与 XAML 固定条宽一致：每行 8 个
        return 8;
    }

    /// <summary>空格：只展开/收起多窗口，不切换 App。</summary>
    public void OnExpandOnly()
    {
        if (!IsOpen || _source.Count == 0) return;
        var app = _source[_appIndex];

        if (_expanded)
        {
            _expanded = false;
            _winIndex = -1;
            WindowPanel.Visibility = Visibility.Collapsed;
            _wins.Clear();
            Dispatcher.InvokeAsync(CenterOnScreen, DispatcherPriority.Background);
            return;
        }

        if (app.Windows.Count > 1)
        {
            _expanded = true;
            _winIndex = 0;
            RebuildWins();
            Dispatcher.InvokeAsync(CenterOnScreen, DispatcherPriority.Background);
        }
    }

    public void OnConfirmKey()
    {
        if (!IsOpen || _source.Count == 0) return;
        Confirm();
    }

    public void Confirm()
    {
        if (!IsOpen || _source.Count == 0)
        {
            HideUi();
            return;
        }
        var app = _source[_appIndex];
        var target = _expanded && _winIndex >= 0 && _winIndex < app.Windows.Count
            ? app.Windows[_winIndex].Hwnd
            : app.LastHwnd;

        var hwnd = target;
        HideUi();

        Dispatcher.BeginInvoke(() =>
        {
            WindowCatalog.Activate(hwnd);
            Dispatcher.BeginInvoke(() => WindowCatalog.Activate(hwnd), DispatcherPriority.ApplicationIdle);
        }, DispatcherPriority.Input);
    }

    public void Cancel() => HideUi();

    public void HideUi()
    {
        IsOpen = false;
        _expanded = false;
        _winIndex = -1;
        Hide();
        _apps.Clear();
        _wins.Clear();
        WindowPanel.Visibility = Visibility.Collapsed;
        SelectedName.Text = "";
    }

    private void RebuildAll()
    {
        _apps.Clear();
        for (var i = 0; i < _source.Count; i++)
        {
            var a = _source[i];
            _apps.Add(new AppVm
            {
                Index = i,
                Name = a.DisplayName,
                Icon = a.Icon,
                ExePath = a.ExePath,
                ToolTip = a.DisplayName + "\n右键隐藏",
                BadgeVisibility = a.Windows.Count > 1 ? Visibility.Visible : Visibility.Collapsed,
                Bg = i == _appIndex ? SelectedBg : Brushes.Transparent
            });
        }
        SelectedName.Text = _source[_appIndex].DisplayName;
        WindowPanel.Visibility = Visibility.Collapsed;
        _wins.Clear();
    }

    private void RefreshAppSelection()
    {
        for (var i = 0; i < _apps.Count; i++)
            _apps[i].Bg = i == _appIndex ? SelectedBg : Brushes.Transparent;
        if (_appIndex >= 0 && _appIndex < _source.Count)
            SelectedName.Text = _source[_appIndex].DisplayName;
    }

    private void RebuildWins()
    {
        _wins.Clear();
        var wins = _source[_appIndex].Windows;
        WindowPanel.Visibility = Visibility.Visible;
        for (var i = 0; i < wins.Count; i++)
        {
            _wins.Add(new WinVm
            {
                Index = i,
                Title = wins[i].Title,
                Bg = i == _winIndex ? WinSelectedBg : Brushes.Transparent
            });
        }
    }

    private void RefreshWinSelection()
    {
        for (var i = 0; i < _wins.Count; i++)
            _wins[i].Bg = i == _winIndex ? WinSelectedBg : Brushes.Transparent;
    }

    private void CenterOnScreen()
    {
        if (!IsVisible) return;
        UpdateLayout();
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 1 || h < 1) return;

        // 浮层跟到「鼠标所在屏」，否则跟前台窗口所在屏（多屏）
        var area = GetTargetWorkAreaDip();
        Left = area.X + (area.Width - w) / 2;
        Top = area.Y + (area.Height - h) / 2;
    }

    private Rect GetTargetWorkAreaDip()
    {
        try
        {
            // 优先鼠标所在屏；拿不到再跟前台窗口
            IntPtr monitor;
            if (Native.GetCursorPos(out var pt) && (pt.X != 0 || pt.Y != 0 || Native.GetForegroundWindow() != IntPtr.Zero))
                monitor = Native.MonitorFromPoint(pt, Native.MonitorDefaultToNearest);
            else
                monitor = Native.MonitorFromWindow(Native.GetForegroundWindow(), Native.MonitorDefaultToNearest);

            var info = new Native.MonitorInfo { CbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.MonitorInfo>() };
            if (monitor != IntPtr.Zero && Native.GetMonitorInfo(monitor, ref info))
            {
                double sx = 1, sy = 1;
                if (Native.GetDpiForMonitor(monitor, 0, out var dpiX, out var dpiY) == 0)
                {
                    sx = dpiX / 96.0;
                    sy = dpiY / 96.0;
                }
                if (sx < 0.1) sx = 1;
                if (sy < 0.1) sy = 1;

                return new Rect(
                    info.RcWork.Left / sx,
                    info.RcWork.Top / sy,
                    (info.RcWork.Right - info.RcWork.Left) / sx,
                    (info.RcWork.Bottom - info.RcWork.Top) / sy);
            }
        }
        catch { /* fall through */ }

        return SystemParameters.WorkArea;
    }

    private void MakeToolWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = Native.GetWindowLong(hwnd, Native.GwlExStyle);
        Native.SetWindowLong(hwnd, Native.GwlExStyle, ex | Native.WsExToolWindow);
    }

    private void OnAppClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AppVm vm })
        {
            _appIndex = vm.Index;
            _expanded = false;
            _winIndex = -1;
            Confirm();
        }
    }

    private void OnAppRightClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { Tag: AppVm vm }) return;
        if (string.IsNullOrWhiteSpace(vm.ExePath)) return;

        var menu = new ContextMenu();
        var hide = new MenuItem { Header = $"隐藏「{vm.Name}」" };
        hide.Click += (_, _) =>
        {
            _cfg.HideExe(vm.ExePath!);
            if (vm.Index >= 0 && vm.Index < _source.Count)
                _source.RemoveAt(vm.Index);
            if (_source.Count == 0)
            {
                Cancel();
                return;
            }
            if (_appIndex >= _source.Count)
                _appIndex = _source.Count - 1;
            _expanded = false;
            _winIndex = -1;
            RebuildAll();
            CenterOnScreen();
        };
        menu.Items.Add(hide);
        menu.IsOpen = true;
        menu.PlacementTarget = sender as UIElement;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
    }

    private void OnWindowClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WinVm vm })
        {
            _winIndex = vm.Index;
            Confirm();
        }
    }

    private sealed class AppVm : INotifyPropertyChanged
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public string? ExePath { get; set; }
        public string ToolTip { get; set; } = "";
        public ImageSource? Icon { get; set; }
        public Visibility BadgeVisibility { get; set; } = Visibility.Collapsed;
        private Brush _bg = Brushes.Transparent;
        public Brush Bg
        {
            get => _bg;
            set { if (Equals(_bg, value)) return; _bg = value; OnPropertyChanged(); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? n = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    private sealed class WinVm : INotifyPropertyChanged
    {
        public int Index { get; set; }
        public string Title { get; set; } = "";
        private Brush _bg = Brushes.Transparent;
        public Brush Bg
        {
            get => _bg;
            set { if (Equals(_bg, value)) return; _bg = value; OnPropertyChanged(); }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? n = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }
}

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
    private bool _handleReady;
    private CancellationTokenSource? _iconCts;

    public event Action? Opened;
    public event Action? ClosedUi;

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
        SourceInitialized += (_, _) =>
        {
            MakeToolWindow();
            _handleReady = true;
        };
        PreviewMouseWheel += OnPreviewMouseWheel;
    }

    public void SetConfig(AppConfig cfg) => _cfg = cfg;

    public IntPtr GetHwnd()
    {
        var helper = new WindowInteropHelper(this);
        if (!_handleReady || helper.Handle == IntPtr.Zero)
            helper.EnsureHandle();
        return helper.Handle;
    }

    public bool IsOpen { get; private set; }

    public void Open(bool backward)
    {
        var hwnd = GetHwnd();
        // 快路径：快照/缓存图标；缺失图标稍后补
        _source = WindowCatalog.CaptureFast(hwnd, _cfg);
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

        // 跳动根因：SizeToContent 多轮改高 + 反复 Center。冻结尺寸后只定一次位再显现。
        IsOpen = true;
        RevealCentered();
        Opened?.Invoke();
        ScheduleIconFill();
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

    private int ColumnsPerRow() => 8;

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
            RelayoutCentered(resizeHwnd: true);
            return;
        }

        if (app.Windows.Count > 1)
        {
            _expanded = true;
            _winIndex = 0;
            // 先解开尺寸冻结再灌列表，并强制同步 HWND 高度（NOSIZE 会把列表裁成空白条）
            UnlockSizeToContent();
            RebuildWins();
            RelayoutCentered(resizeHwnd: true);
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
        var wasOpen = IsOpen;
        IsOpen = false;
        _expanded = false;
        _winIndex = -1;
        _iconCts?.Cancel();
        Hide();
        Opacity = 1;
        UnlockSizeToContent();
        _apps.Clear();
        _wins.Clear();
        WindowPanel.Visibility = Visibility.Collapsed;
        SelectedName.Text = "";
        if (wasOpen) ClosedUi?.Invoke();
    }

    private void ScheduleIconFill()
    {
        _iconCts?.Cancel();
        _iconCts = new CancellationTokenSource();
        var token = _iconCts.Token;
        var missing = _source
            .Select((a, i) => (a, i))
            .Where(t => t.a.Icon == null && !string.IsNullOrWhiteSpace(t.a.ExePath))
            .ToList();
        if (missing.Count == 0) return;

        // 图标抽取放 UI 线程，避免 WPF Imaging 跨线程问题；每次只补几个，穿插优先级
        Dispatcher.BeginInvoke(() =>
        {
            var filled = 0;
            foreach (var (app, index) in missing)
            {
                if (token.IsCancellationRequested || !IsOpen) return;
                var path = app.ExePath!;
                WindowCatalog.EnsureIconCached(path);
                var icon = WindowCatalog.TryGetCachedIcon(path);
                if (icon != null)
                {
                    app.Icon = icon;
                    if (index >= 0 && index < _apps.Count &&
                        string.Equals(_apps[index].ExePath, path, StringComparison.OrdinalIgnoreCase))
                        _apps[index].Icon = icon;
                }
                if (++filled >= 6)
                {
                    // 让出一帧再继续
                    Dispatcher.BeginInvoke(() => ScheduleIconFill(), DispatcherPriority.Background);
                    return;
                }
            }
        }, DispatcherPriority.Background);
    }

    private void RebuildAll()
    {
        _apps.Clear();
        for (var i = 0; i < _source.Count; i++)
        {
            var a = _source[i];
            // 打开瞬间再舔一次缓存，避免快照里图标还空
            a.Icon ??= WindowCatalog.TryGetCachedIcon(a.ExePath);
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
        var wins = _source[_appIndex].Windows;
        // 先 Visible 再改 Items，避免 Collapsed→Visible 同帧 ItemsControl 不生成容器
        WindowPanel.Visibility = Visibility.Visible;
        _wins.Clear();
        for (var i = 0; i < wins.Count; i++)
        {
            var title = string.IsNullOrWhiteSpace(wins[i].Title) ? $"窗口 {i + 1}" : wins[i].Title;
            _wins.Add(new WinVm
            {
                Index = i,
                Title = title,
                Bg = i == _winIndex ? WinSelectedBg : Brushes.Transparent
            });
        }
        WindowList.UpdateLayout();
    }

    private void RefreshWinSelection()
    {
        for (var i = 0; i < _wins.Count; i++)
            _wins[i].Bg = i == _winIndex ? WinSelectedBg : Brushes.Transparent;
    }

    private void RevealCentered()
    {
        // 屏外量高 → 冻结 SizeToContent → 一次 SetWindowPos 落到最终点 → 再显现
        Opacity = 0;
        UnlockSizeToContent();
        Left = -32000;
        Top = -32000;
        if (!IsVisible)
            Show();

        UpdateLayout();
        FreezeCurrentSize();

        var (area, sx, sy) = GetTargetWorkAreaDipAndScale();
        var left = area.X + (area.Width - Width) / 2;
        var top = area.Y + (area.Height - Height) / 2;
        MoveWindowDip(left, top, sx, sy, resizeHwnd: false);
        Opacity = 1;
    }

    /// <summary>展开/收起窗口列表时同步重测并居中（此时用户预期会变高）。</summary>
    private void RelayoutCentered(bool resizeHwnd = true)
    {
        UnlockSizeToContent();
        UpdateLayout();
        FreezeCurrentSize();
        UpdateLayout();
        var (area, sx, sy) = GetTargetWorkAreaDipAndScale();
        MoveWindowDip(
            area.X + (area.Width - Width) / 2,
            area.Y + (area.Height - Height) / 2,
            sx, sy,
            resizeHwnd);
    }

    private void CenterOnScreen() => RelayoutCentered(resizeHwnd: true);

    private void UnlockSizeToContent()
    {
        SizeToContent = SizeToContent.WidthAndHeight;
        ClearValue(WidthProperty);
        ClearValue(HeightProperty);
    }

    private void FreezeCurrentSize()
    {
        var w = ActualWidth > 1 ? ActualWidth : 924;
        var h = ActualHeight > 1 ? ActualHeight : 200;
        SizeToContent = SizeToContent.Manual;
        Width = w;
        Height = h;
    }

    private void MoveWindowDip(double left, double top, double sx, double sy, bool resizeHwnd)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            var x = (int)Math.Round(left * sx);
            var y = (int)Math.Round(top * sy);
            if (resizeHwnd)
            {
                var cx = Math.Max(1, (int)Math.Round(ActualWidth * sx));
                var cy = Math.Max(1, (int)Math.Round(ActualHeight * sy));
                Native.SetWindowPos(
                    hwnd, IntPtr.Zero, x, y, cx, cy,
                    Native.SwpNozorder | Native.SwpNoactivate);
            }
            else
            {
                Native.SetWindowPos(
                    hwnd, IntPtr.Zero, x, y, 0, 0,
                    Native.SwpNosize | Native.SwpNozorder | Native.SwpNoactivate | Native.SwpNoredraw);
            }
        }
        Left = left;
        Top = top;
    }

    private Rect GetTargetWorkAreaDip()
    {
        var (area, _, _) = GetTargetWorkAreaDipAndScale();
        return area;
    }

    private (Rect area, double sx, double sy) GetTargetWorkAreaDipAndScale()
    {
        try
        {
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

                var area = new Rect(
                    info.RcWork.Left / sx,
                    info.RcWork.Top / sy,
                    (info.RcWork.Right - info.RcWork.Left) / sx,
                    (info.RcWork.Bottom - info.RcWork.Top) / sy);
                return (area, sx, sy);
            }
        }
        catch { /* fall through */ }

        return (SystemParameters.WorkArea, 1, 1);
    }

    private void MakeToolWindow()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = Native.GetWindowLong(hwnd, Native.GwlExStyle);
        Native.SetWindowLong(hwnd, Native.GwlExStyle, ex | Native.WsExToolWindow);
    }

    private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!IsOpen) return;
        Cycle(e.Delta > 0 ? -1 : +1);
        e.Handled = true;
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
            ScheduleIconFill();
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
        private ImageSource? _icon;
        public ImageSource? Icon
        {
            get => _icon;
            set { if (Equals(_icon, value)) return; _icon = value; OnPropertyChanged(); }
        }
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

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Edge;

public sealed class EdgeHotspot : IDisposable
{
    /// <summary>顶边热区的逻辑高度（DIP）；物理高度 = 3 DIP × 该屏缩放，由 ScreenGeometry 换算。</summary>
    public const double HotspotHeight = 3;

    private const int DwellThresholdMs = 150;
    private const int PollIntervalMs = 50;

    // 分层窗口（AllowsTransparency）按像素 alpha 做命中测试：alpha = 0 的像素会穿透到
    // 下面的窗口，`Brushes.Transparent` 的 3px 热区因此永远收不到鼠标。用 1/255 的
    // 近全透明黑色：肉眼不可见，但 alpha > 0 让热区成为命中目标（spec §4 要求热区不穿透）。
    private static readonly Brush HitTestableClear = CreateHitTestableClear();

    private readonly Window _window;
    private readonly DwellTimer _dwell;
    private readonly DispatcherTimer _timer;
    private bool _closed;

    public event Action? Triggered;

    /// <summary>本热区所在显示器的物理边界与缩放。</summary>
    public ScreenGeometry Geometry { get; private set; }

    /// <summary>ScreenManager 填的显示器标识，只用于日志。</summary>
    public string DeviceName { get; init; } = "";

    public EdgeHotspot(ScreenGeometry geometry)
    {
        Geometry = geometry;
        _dwell = new DwellTimer(new SystemClock(), TimeSpan.FromMilliseconds(DwellThresholdMs));
        _window = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = HitTestableClear,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            ResizeMode = ResizeMode.NoResize,
            // WPF 坐标是 DIP；真实外框在 SourceInitialized 里用物理像素钉死。
            Left = geometry.Left / geometry.Scale,
            Top = geometry.Top / geometry.Scale,
            Width = geometry.DipWidth,
            Height = HotspotHeight
        };
        _window.SourceInitialized += (_, _) =>
        {
            MakeNoActivate(_window);
            ApplyPlacement(log: true);
        };
        _window.Loaded += OnWindowLoaded;
        _window.SizeChanged += OnWindowSizeChanged;
        _window.DpiChanged += OnDpiChanged;
        _window.MouseEnter += (_, _) => _dwell.Enter();
        _window.MouseLeave += (_, _) => _dwell.Leave();

        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(PollIntervalMs)
        };
        _timer.Tick += (_, _) =>
        {
            if (_dwell.Tick()) Triggered?.Invoke();
        };
    }

    private static Brush CreateHitTestableClear()
    {
        var brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        brush.Freeze();
        return brush;
    }

    /// <summary>工具窗口 + 不激活：不出现在 Alt+Tab、点击/悬停都不抢焦点。</summary>
    private static void MakeNoActivate(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex));
    }

    private void OnWindowLoaded(object? sender, RoutedEventArgs e) => ApplyPlacement(log: false);

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs e) => EnsurePlacement();

    /// <summary>
    /// 热区高度保持 3 DIP，但物理高度随缩放变化（125% → 4px，150% → 5px）。
    /// </summary>
    private void ApplyPlacement(bool log)
    {
        var hwnd = new WindowInteropHelper(_window).Handle;
        if (hwnd == IntPtr.Zero) return;

        var g = Geometry;
        var physical = g.PlacementRect(HotspotHeight);
        var ok = NativeMethods.SetWindowPos(
            hwnd, NativeMethods.HWND_TOPMOST,
            physical.Left, physical.Top, physical.Width, physical.Height,
            NativeMethods.SWP_NOACTIVATE);

        if (!log) return;

        NativeMethods.GetWindowRect(hwnd, out var rect);
        var dpi = VisualTreeHelper.GetDpi(_window);
        Log.Info(
            $"hotspot 放置 device={DeviceName} bounds={g.PhysicalBounds} " +
            $"rect={rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top} " +
            $"actual={_window.ActualWidth:0.##}x{_window.ActualHeight:0.##}dip " +
            $"dpi={dpi.DpiScaleX:0.###} ok={ok}");
    }

    /// <summary>缩放变化：物理边界不变，DIP 宽度与物理高度按新缩放重算。</summary>
    private void OnDpiChanged(object? sender, DpiChangedEventArgs e)
    {
        var scale = e.NewDpi.DpiScaleX > 0 ? e.NewDpi.DpiScaleX : Geometry.Scale;
        Geometry = Geometry.WithScale(scale);
        _window.Width = Geometry.DipWidth;
        Log.Info($"hotspot DPI 变化 device={DeviceName} {e.OldDpi.DpiScaleX:0.###}→{e.NewDpi.DpiScaleX:0.###} " +
                 $"width={_window.Width:0.##}dip height={HotspotHeight:0.##}dip");
        ApplyPlacement(log: true);
    }

    private void EnsurePlacement()
    {
        var expectedHeight = Geometry.ToDip(Geometry.PlacementRect(HotspotHeight).Height);
        if (Math.Abs(_window.ActualWidth - Geometry.DipWidth) > 0.5 ||
            Math.Abs(_window.ActualHeight - expectedHeight) > 0.5)
        {
            ApplyPlacement(log: false);
        }
    }

    public void Show()
    {
        if (_closed) return;
        _window.Show();
        _timer.Start();
    }

    /// <summary>截图期间把热区藏起来，避免压在覆盖层上。</summary>
    public void Hide()
    {
        _timer.Stop();
        if (_window.IsVisible) _window.Hide();
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        _window.Loaded -= OnWindowLoaded;
        _window.SizeChanged -= OnWindowSizeChanged;
        _window.DpiChanged -= OnDpiChanged;
        if (_window.IsLoaded || _window.IsVisible) _window.Close();
    }

    public void Dispose() => Close();
}

using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Line;

/// <summary>
/// 底板的视觉背景层：一条与 LineWindow 完全相同几何/动画的连续深色（带亚克力）矩形。
/// T8 之前 LineWindow 自带的 Backdrop border 会被窗口 region 裁掉，屏幕露桌面；
/// 这一层**不做任何 region、不做任何输入**（WS_EX_TRANSPARENT 让鼠标穿透），
/// 只负责把那条 220 DIP 的深色底板画回来。LineWindow 的相框/绳子画在它上面。
///
/// 动画不自己跑弹簧：由 LineWindow 每帧 tick 把当前 Slide.Y 同步进来
/// （<see cref="SetSlideOffset"/>），线驱动两个窗口的同一个位移值，永远不会错位。
/// </summary>
public partial class BackdropWindow : Window
{
    /// <summary>和 LineWindow.LineHeight 一致，底板矩形的逻辑高度（DIP）。</summary>
    public const double BackdropHeight = 220;

    private readonly ScreenGeometry _geometry;
    private HwndSource? _source;
    private bool _closed;

    public ScreenGeometry Geometry => _geometry;

    /// <summary>底板窗口句柄（尚未创建时是 Zero）。LineWindow 用它做显式层级排序。</summary>
    public IntPtr Handle => _source?.Handle ?? IntPtr.Zero;

    public BackdropWindow(ScreenGeometry geometry)
    {
        InitializeComponent();
        _geometry = geometry;

        // WPF 坐标是 DIP，只当创建窗口的提示；真实外框在 SourceInitialized 用物理像素钉死。
        // 窗口本身只有 BackdropHeight 那么高（不是整屏），这样它在屏幕下方根本不存在，
        // 不可能挡住桌面内容。
        Left = geometry.Left / geometry.Scale;
        Top = geometry.Top / geometry.Scale;
        Width = geometry.DipWidth;
        Height = BackdropHeight;
        Slide.Y = -BackdropHeight;   // 初始收起在屏幕顶外
        WindowStartupLocation = WindowStartupLocation.Manual;

        SourceInitialized += (_, _) =>
        {
            WindowChrome.MakeToolWindow(this);
            MakeTransparent();
            _source = (HwndSource)PresentationSource.FromVisual(this)!;
            ApplyPlacement(log: true);
            // 亚克力 加在最底层的底板窗口上；失败回退纯色。
            if (!Acrylic.TryEnable(this))
                Backdrop.Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x10, 0x10, 0x14));
        };

        Loaded += (_, _) => ApplyPlacement(log: false);
    }

    /// <summary>
    /// WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT：
    /// 底板绝不激活、不进 Alt+Tab，且鼠标点击直接穿透到下面——输入全归 LineWindow。
    /// </summary>
    private void MakeTransparent()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        ex |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TRANSPARENT;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>把窗口外框钉成显示器的物理像素矩形（与 LineWindow 同一块屏、完全对齐）。</summary>
    private void ApplyPlacement(bool log)
    {
        if (_closed || _source is null) return;
        var hwnd = _source.Handle;
        if (hwnd == IntPtr.Zero) return;

        var g = _geometry;
        // 只盖顶部那一条（220 DIP × 缩放），不铺整屏：窗口一高就会变成盖在屏幕上的深色层。
        var heightPx = (int)Math.Ceiling(BackdropHeight * g.Scale);
        var ok = NativeMethods.SetWindowPos(
            hwnd, NativeMethods.HWND_TOPMOST,
            g.Left, g.Top, g.Width, heightPx,
            NativeMethods.SWP_NOACTIVATE);

        if (!log) return;

        NativeMethods.GetWindowRect(hwnd, out var rect);
        var dpi = VisualTreeHelper.GetDpi(this);
        Log.Info(
            $"backdrop 放置 bounds={g.PhysicalBounds} " +
            $"rect={rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top} " +
            $"actual={ActualWidth:0.##}x{ActualHeight:0.##}dip dpi={dpi.DpiScaleX:0.###} ok={ok}");
    }

    /// <summary>
    /// LineWindow 每帧把当前弹簧位移同步进来。同一数值画在两个窗口的同名 TranslateTransform 上，
    /// 因此底板的滑入/滑出与线完全同步。
    /// </summary>
    public void SetSlideOffset(double slideDip)
    {
        if (_closed) return;
        Slide.Y = slideDip;
    }

    /// <summary>缩放变化：物理边界不变，DIP 尺寸按新缩放重算；供 LineWindow.OnDpiChanged 转发。</summary>
    public void UpdateScale(double scale)
    {
        if (_closed) return;
        // Geometry 是 init-only，这里把窗口 DIP 尺寸按新缩放校正，物理外框仍由 ApplyPlacement 钉死。
        Width = _geometry.WithScale(scale).DipWidth;
        Height = BackdropHeight;
        ApplyPlacement(log: true);
    }

    /// <summary>重建/退出时关掉窗口（与 LineWindow 生死与共）。</summary>
    public void CloseWindow()
    {
        if (_closed) return;
        _closed = true;
        if (IsLoaded || IsVisible) Close();
        _source = null;
    }
}
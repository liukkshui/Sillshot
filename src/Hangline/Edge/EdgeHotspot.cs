using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Interop;
using Forms = System.Windows.Forms;

namespace Hangline.Edge;

public sealed class EdgeHotspot : IDisposable
{
    /// <summary>顶边热区的逻辑高度（DIP）；Task 11 按每屏 DPI 换算成物理像素。</summary>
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

    public event Action? Triggered;

    public EdgeHotspot(Forms.Screen screen)
    {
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
            Left = screen.Bounds.Left,
            Top = screen.Bounds.Top,
            Width = screen.Bounds.Width,
            Height = HotspotHeight
        };
        _window.SourceInitialized += (_, _) => MakeNoActivate(_window);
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

    public void Show()
    {
        _window.Show();
        _timer.Start();
    }

    public void Close()
    {
        _timer.Stop();
        _window.Close();
    }

    public void Dispose() => Close();
}

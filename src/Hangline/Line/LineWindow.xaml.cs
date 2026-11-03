using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Interop;
using Forms = System.Windows.Forms;

namespace Hangline.Line;

public partial class LineWindow : Window
{
    public const double LineHeight = 220;
    private readonly Spring _spring = new(-LineHeight) { Target = -LineHeight };
    private readonly DispatcherTimer _ticker;
    private DateTime _lastTick;

    public bool IsOpen { get; private set; }

    /// <summary>鼠标进出条子；后续自动收起订阅它。</summary>
    public event Action? HoverChanged;

    public LineWindow(Forms.Screen screen)
    {
        InitializeComponent();
        Left = screen.Bounds.Left;
        Top = screen.Bounds.Top;
        Width = screen.Bounds.Width;
        Height = LineHeight;
        Slide.Y = -LineHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        SourceInitialized += (_, _) => WindowChrome.MakeToolWindow(this);
        MouseEnter += (_, _) => HoverChanged?.Invoke();
        MouseLeave += (_, _) => HoverChanged?.Invoke();

        _ticker = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(8)
        };
        _ticker.Tick += OnTick;

        // 窗口关掉后 timer 不能再碰已经拆掉的视觉树（Task 8/11 会重建条子）。
        Closed += (_, _) =>
        {
            _ticker.Stop();
            _ticker.Tick -= OnTick;
        };
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        if (_spring.Step(dt)) _ticker.Stop();
        Slide.Y = _spring.Value;
    }

    public void SlideIn()
    {
        IsOpen = true;
        if (!IsVisible) Show();
        _spring.Target = 0;
        StartTicking();
    }

    public void SlideOut()
    {
        IsOpen = false;
        _spring.Target = -LineHeight;
        StartTicking();
    }

    private void StartTicking()
    {
        _lastTick = DateTime.UtcNow;
        _ticker.Start();
    }
}

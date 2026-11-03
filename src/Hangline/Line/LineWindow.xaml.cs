using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Interop;
using Forms = System.Windows.Forms;

namespace Hangline.Line;

public partial class LineWindow : Window
{
    public const double LineHeight = 220;

    private readonly ShotStore _store;
    private readonly List<PegView> _pegs = new();
    private readonly RopeVisual _rope = new() { IsHitTestVisible = false };
    private readonly Spring _spring = new(-LineHeight) { Target = -LineHeight };
    private readonly DispatcherTimer _ticker;
    private DateTime _lastTick;
    private Guid? _lastNewestId;
    private HwndSource? _source;
    private bool _closed;

    public bool IsOpen { get; private set; }

    public LineWindow(Forms.Screen screen, ShotStore store)
    {
        InitializeComponent();
        _store = store;
        Left = screen.Bounds.Left;
        Top = screen.Bounds.Top;
        Width = screen.Bounds.Width;
        Height = LineHeight;
        Slide.Y = -LineHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _ticker = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(8)
        };
        _ticker.Tick += OnTick;

        SourceInitialized += (_, _) =>
        {
            WindowChrome.MakeToolWindow(this);
            _source = (HwndSource)PresentationSource.FromVisual(this)!;
            _source.AddHook(NcHitTestHook);
        };

        // 窗口关掉后 timer 不能再碰已经拆掉的视觉树（Task 8/11 会重建条子）。
        Closed += (_, _) =>
        {
            _closed = true;
            _ticker.Stop();
            _ticker.Tick -= OnTick;
            _store.Changed -= OnStoreChanged;
            _source?.RemoveHook(NcHitTestHook);
        };

        Stage.Children.Add(_rope);
        _store.Changed += OnStoreChanged;
        RebuildPegs();
    }

    private void OnStoreChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(RebuildPegs);

    /// <summary>把 store 的内容同步成 Canvas 上的相框；顺序 = 钉住的在前，各组内新的在前。</summary>
    private void RebuildPegs()
    {
        if (_closed) return;

        foreach (var peg in _pegs) Stage.Children.Remove(peg);
        _pegs.Clear();

        var ordered = _store.Shots
            .Select((shot, index) => (Shot: shot, Index: index))
            .OrderByDescending(x => x.Shot.Pinned)
            .ThenByDescending(x => x.Shot.CreatedAt)
            .ThenByDescending(x => x.Index)          // 同一时刻：store 里靠后的更新
            .Select(x => x.Shot)
            .ToList();

        for (var i = 0; i < ordered.Count; i++)
        {
            var peg = new PegView(ordered[i]);
            Panel.SetZIndex(peg, ordered.Count - i); // 重叠时新图/钉住的压在上面
            _pegs.Add(peg);
            Stage.Children.Add(peg);
        }

        LayoutPegs();

        // 只有“最新那张换了”才播落下摆动；删除/重排不重播。
        var newest = _store.Shots
            .Select((shot, index) => (Shot: shot, Index: index))
            .OrderByDescending(x => x.Shot.CreatedAt)
            .ThenByDescending(x => x.Index)
            .Select(x => x.Shot)
            .FirstOrDefault();

        if (newest is not null && newest.Id != _lastNewestId)
        {
            _pegs.FirstOrDefault(p => p.Shot.Id == newest.Id)?.PlayDrop();
            StartTicking();
        }
        _lastNewestId = newest?.Id;
    }

    private void LayoutPegs()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        if (double.IsNaN(width) || width < 0) width = 0;

        if (_pegs.Count == 0)
        {
            _rope.Layout(width, Array.Empty<double>());
            return;
        }

        const double side = 24;
        const double maxSpacing = 260;
        var maxPeg = _pegs.Max(p => p.Width);
        var usable = Math.Max(0, width - side * 2 - maxPeg);

        // 空间不够时允许相框叠压（步长缩小），但绝不飞到屏幕外；空间富余时也不摊得太开。
        var spacing = _pegs.Count > 1 ? Math.Min(maxSpacing, usable / (_pegs.Count - 1)) : 0;

        var centers = new List<double>(_pegs.Count);
        for (var i = 0; i < _pegs.Count; i++)
        {
            var center = side + maxPeg / 2 + i * spacing;
            centers.Add(center);
            _pegs[i].CenterX = center;
            Canvas.SetLeft(_pegs[i], center - _pegs[i].Width / 2);
            Canvas.SetTop(_pegs[i], 14);
        }

        _rope.Layout(width, centers);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        LayoutPegs();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = (now - _lastTick).TotalSeconds;
        _lastTick = now;

        var slideSettled = _spring.Step(dt);
        Slide.Y = _spring.Value;

        var pegsSettled = true;
        foreach (var peg in _pegs)
        {
            if (!peg.StepSway(dt)) pegsSettled = false;
        }

        // 滑入/滑出停稳还不算完：还有任何相框在摆，就要继续 tick。
        if (slideSettled && pegsSettled) _ticker.Stop();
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
        if (!_ticker.IsEnabled) _ticker.Start();
    }

    // 整条背景（#E6101014）在分层窗口里是可命中的；只有相框该吃鼠标，
    // 其余区域回 HTTRANSPARENT 让点击穿到下面的窗口。
    private IntPtr NcHitTestHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // 点相框只做任务 9 的手势，绝不让条子抢前台/键盘焦点。
        if (msg == NativeMethods.WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }

        if (msg != NativeMethods.WM_NCHITTEST) return IntPtr.Zero;

        var raw = lParam.ToInt64();
        var screenPoint = new Point((short)(raw & 0xFFFF), (short)((raw >> 16) & 0xFFFF));
        handled = true;
        return new IntPtr(IsOverFrame(screenPoint) ? NativeMethods.HTCLIENT : NativeMethods.HTTRANSPARENT);
    }

    private bool IsOverFrame(Point screenPoint)
    {
        Point local;
        try
        {
            local = PointFromScreen(screenPoint);
        }
        catch (InvalidOperationException)
        {
            // 窗口还没接上 PresentationSource（创建早期）：宁可不吃鼠标。
            return false;
        }

        var hit = InputHitTest(local) as DependencyObject;
        while (hit is not null)
        {
            if (hit is PegView) return true;
            hit = VisualTreeHelper.GetParent(hit);
        }
        return false;
    }
}

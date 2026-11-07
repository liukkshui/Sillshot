using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Capture;

/// <summary>
/// 冻结帧覆盖层：把抓下来的整块虚拟屏铺满每个显示器，让用户拖一个矩形，返回裁好的位图。
///
/// 坐标约定：<c>_frozen</c> 是**物理像素**，窗口 Left/Top/Width/Height 与鼠标事件是 **DIP**。
/// 因此 <c>_selection</c>/<c>_startPx</c> 一律存物理像素（CroppedBitmap 要的就是像素），
/// 只在两个边界换算：鼠标事件 DIP→px（乘 scale）、绘制与窗口几何 px→DIP（除 scale）。
/// 不这么做的话 125% 缩放下覆盖层会大 1.25 倍、选区整体错位。
///
/// 单屏缩放假设：整个虚拟屏共用一个 scale。混合 DPI 的多屏没法用单个覆盖层同时对齐两套
/// 比例，Task 11 的按屏覆盖层会取代这里。
/// </summary>
public partial class CaptureOverlay : Window
{
    private readonly BitmapSource _frozen;
    private readonly double _scale;
    private readonly int _originX;
    private readonly int _originY;
    private bool _dragging;
    private Point _startPx;
    private Int32Rect _selection;
    private BitmapSource? _result;

    /// <summary>v0.3.2：光标悬停处识别到的顶层窗口矩形（物理像素，绝对屏幕坐标）；null 表示没有。</summary>
    private Int32Rect? _hoverWindow;

    /// <summary>悬停探测节流：上次探测的 TickCount64。</summary>
    private long _lastHoverProbeTick;

    /// <summary>本次按下到抬起之间是否移动过（用于区分"单击"与"拖框"）。</summary>
    private bool _movedWhilePressed;

    /// <summary>悬停探测的最小间隔（毫秒）。太频繁会拖慢覆盖层。</summary>
    private const int HoverProbeIntervalMs = 50;

    /// <summary>判定为"单击"的最大位移（像素）。超过就算拖框。</summary>
    private const int ClickSlopPx = 4;

    /// <summary>选区四角的调整把手（v0.3.2 Task 10）。</summary>
    private readonly List<Border> _handles = new();

    /// <param name="frozen">冻结后的物理像素位图（BGRA32，@96 DPI 元数据）。</param>
    /// <param name="originX">虚拟屏左上角的物理像素 X（多屏时可能为负）。</param>
    /// <param name="originY">虚拟屏左上角的物理像素 Y。</param>
    /// <param name="scale">显示器的 dpi/96；覆盖层用它把物理像素换成 DIP。</param>
    public CaptureOverlay(BitmapSource frozen, int originX, int originY, double scale)
    {
        if (!(scale > 0) || double.IsInfinity(scale))
            throw new ArgumentOutOfRangeException(nameof(scale), scale, "缩放比例必须是正数");

        InitializeComponent();
        _frozen = frozen;
        _scale = scale;
        _originX = originX;
        _originY = originY;
        Frozen.Source = frozen;

        // 物理像素 → DIP。WindowStartupLocation 必须是 Manual，否则会被系统摆到居中/默认位置。
        Left = originX / scale;
        Top = originY / scale;
        Width = frozen.PixelWidth / scale;
        Height = frozen.PixelHeight / scale;
        WindowStartupLocation = WindowStartupLocation.Manual;

        // 一进来就整屏压暗：冻结帧本身不动，只是告诉用户覆盖层已经接管了输入。
        ResetSelection();

        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
        Closed += (_, _) =>
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
        };
    }

    /// <summary>
    /// 模态显示覆盖层；用户框选返回裁剪结果，Esc/右键取消返回 null。
    /// 小于 4px 的空拖会被忽略，覆盖层留在原地等下一次拖。
    /// </summary>
    public BitmapSource? ShowDialogAndCapture()
    {
        _result = null;
        ShowDialog();
        return _result;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // 只加 WS_EX_TOOLWINDOW（不列进 Alt+Tab / 任务切换器），刻意不加 WS_EX_NOACTIVATE：
        // 覆盖层要靠键盘焦点收 Esc，不能激活就没法取消。
        // Alt+Tab 的登记发生在窗口显示之前，所以这个标志必须在 ShowDialog 之前设好。
        var hwnd = new WindowInteropHelper(this).Handle;
        var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        NativeMethods.SetWindowLongPtr(
            hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex | NativeMethods.WS_EX_TOOLWINDOW));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Activate();
        Focus();

        var dpi = VisualTreeHelper.GetDpi(this);
        if (Math.Abs(dpi.DpiScaleX - _scale) > 0.01)
            Log.Error($"覆盖层 DPI 不一致：窗口={dpi.DpiScaleX:F3} 传入={_scale:F3}，选区会偏移");
        Log.Debug($"覆盖层 {_frozen.PixelWidth}x{_frozen.PixelHeight}px scale={_scale:F3} " +
                  $"窗口={Left:F1},{Top:F1} {Width:F1}x{Height:F1}dip");
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (_dragging) return;
        _dragging = true;
        _movedWhilePressed = false;
        _startPx = ToPx(e.GetPosition(Root));
        // 新的一次拖选从空白开始，不沿用上一次留下的框（包括空拖之后残留的）。
        ResetSelection();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        // v0.3.2：没在拖的时候，节流探测光标下的窗口并画悬停预览。
        if (!_dragging)
        {
            ProbeHoverWindow(e.GetPosition(Root));
            return;
        }

        // 左键还必须真的按着：鼠标捕获可能已经丢了（Alt+Tab、别的窗口 SetCapture、UAC 弹窗），
        // 只信 _dragging 的话选区会跟着不按键的光标跑，下一次零星的松开还会提交出一个假矩形。
        if (e.LeftButton != MouseButtonState.Pressed) return;

        var now = ToPx(e.GetPosition(Root));
        if (Math.Abs(now.X - _startPx.X) > ClickSlopPx || Math.Abs(now.Y - _startPx.Y) > ClickSlopPx)
        {
            _movedWhilePressed = true;   // 认定是拖框，不是单击
        }
        UpdateSelection(e.GetPosition(Root));
    }

    /// <summary>
    /// 探测光标下的顶层窗口，命中的话画青色高亮框（v0.3.2）。
    /// 必须上溯到 GA_ROOT —— 否则浏览器会给一个铺满屏的渲染子窗口。
    /// </summary>
    private void ProbeHoverWindow(Point dip)
    {
        var now = Environment.TickCount64;
        if (now - _lastHoverProbeTick < HoverProbeIntervalMs) return;
        _lastHoverProbeTick = now;

        try
        {
            var rect = NativeMethods.WindowRectUnderCursor();
            if (rect is null)
            {
                ClearHover();
                return;
            }

            var r = rect.Value;
            var w = r.Right - r.Left;
            var h = r.Bottom - r.Top;

            // 排除本进程窗口 + 太小的窗口。
            var child = NativeMethods.WindowFromPoint(CursorPoint());
            var sameProcess = child != IntPtr.Zero && NativeMethods.IsForegroundOfThisProcess(child);
            if (!WindowPickPolicy.ShouldAdopt(w, h, sameProcess, isVisible: true))
            {
                ClearHover();
                return;
            }

            // 绝对屏幕坐标 → 相对冻结帧的物理像素。
            var (lx, ly, lw, lh) = WindowPickPolicy.ToFrameLocal(
                r.Left, r.Top, r.Right, r.Bottom, _originX, _originY);
            if (lw <= 0 || lh <= 0)
            {
                ClearHover();
                return;
            }

            _hoverWindow = new Int32Rect(lx, ly, lw, lh);
            RenderHover(lx, ly, lw, lh);
        }
        catch
        {
            // 探测纯属增强体验，任何异常都不该让覆盖层崩掉。
            ClearHover();
        }
    }

    private static NativeMethods.POINT CursorPoint()
    {
        NativeMethods.GetCursorPos(out var p);
        return p;
    }

    private void RenderHover(int px, int py, int pw, int ph)
    {
        // 物理像素 → DIP
        var dip = new Rect(px / _scale, py / _scale, pw / _scale, ph / _scale);

        HoverFrame.Visibility = Visibility.Visible;
        HoverFrame.Width = dip.Width;
        HoverFrame.Height = dip.Height;
        Canvas.SetLeft(HoverFrame, dip.X);
        Canvas.SetTop(HoverFrame, dip.Y);

        HoverText.Text = $"{pw} × {ph}（单击选中该窗口）";
        HoverTag.Visibility = Visibility.Visible;
        Canvas.SetLeft(HoverTag, Math.Max(0, dip.X));
        Canvas.SetTop(HoverTag, Math.Max(0, dip.Y + dip.Height + 4));
    }

    private void ClearHover()
    {
        _hoverWindow = null;
        HoverFrame.Visibility = Visibility.Collapsed;
        HoverTag.Visibility = Visibility.Collapsed;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_dragging) return;
        // 拖到一半被打断：丢掉半成品选区，等用户重新拖。
        _dragging = false;
        ResetSelection();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        _dragging = false;
        // 收尾也要更新：消息队列可能把最后一次 move 合并掉，只按 up 的位置重新算一遍。
        UpdateSelection(e.GetPosition(Root));
        if (IsMouseCaptured) ReleaseMouseCapture();

        // v0.3.2：区分「单击」与「拖框」。
        if (!_movedWhilePressed)
        {
            // 单击且当前有悬停窗口 → 直接把那个窗口作为选区并提交，一步到位。
            if (_hoverWindow is { } hw && hw.Width > 0 && hw.Height > 0)
            {
                _selection = hw;
                RenderSelection();
                Log.Debug($"单击采纳窗口 {hw.X},{hw.Y} {hw.Width}x{hw.Height}px");
                Commit();
                return;
            }

            // 单击但没有悬停窗口：留在覆盖层里等下一次拖（与空拖同处理）。
            ResetSelection();
            return;
        }

        if (!SelectionMath.IsUsable(_selection))
        {
            // 空拖/误点：只有 Esc 和右键能取消整个截图，这里留在覆盖层里等下一次拖。
            ResetSelection();
            return;
        }

        // v0.3.2 Task 10：松手后**不立即提交**，停在可调整状态（八把手），
        // 让用户能再改框选区域；按 Enter / 双击 / 点确认才提交。
        ShowAdjustHandles();
    }

    /// <summary>右键取消（brief Step 7）。</summary>
    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        e.Handled = true;
        Cancel();
    }

    private void UpdateSelection(Point dip)
    {
        var px = ToPx(dip);
        var rect = SelectionMath.Normalize((int)_startPx.X, (int)_startPx.Y, (int)px.X, (int)px.Y);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) rect = SelectionMath.Square(rect);
        _selection = SelectionMath.Clamp(rect, _frozen.PixelWidth, _frozen.PixelHeight);
        RenderSelection();
    }

    /// <summary>DIP → 物理像素。鼠标位置从这个边界进入像素世界。</summary>
    private Point ToPx(Point dip) => new(dip.X * _scale, dip.Y * _scale);

    private void RenderSelection()
    {
        // 物理像素 → DIP。画布上的所有元素都活在 DIP 里。
        var sel = new Rect(_selection.X / _scale, _selection.Y / _scale,
            _selection.Width / _scale, _selection.Height / _scale);

        Sel.Visibility = Visibility.Visible;
        Sel.Width = sel.Width;
        Sel.Height = sel.Height;
        Canvas.SetLeft(Sel, sel.X);
        Canvas.SetTop(Sel, sel.Y);

        // 暗幕用 EvenOdd 在整屏矩形里挖掉选区：洞里的冻结帧保持原样，洞外压暗。
        Dim.Data = new RectangleGeometry(
                new Rect(0, 0, _frozen.PixelWidth / _scale, _frozen.PixelHeight / _scale))
            .WithHole(sel);

        SizeText.Text = $"{_selection.Width} × {_selection.Height}";
        SizeTag.Visibility = Visibility.Visible;
        Canvas.SetLeft(SizeTag, Math.Max(0, sel.X));
        Canvas.SetTop(SizeTag, Math.Max(0, sel.Y - 26));
    }

    /// <summary>
    /// 松手后的"可调整"状态（v0.3.2 Task 10）：在选区四角画四个把手，
    /// 提示用户还能继续改；真正改框由 UpdateSelection 的后续拖动做。
    /// </summary>
    private void ShowAdjustHandles()
    {
        // 四个角各画一个小方块（视觉提示 + 可拖动）。
        if (_handles.Count == 0)
        {
            for (var i = 0; i < 4; i++)
            {
                var b = new Border
                {
                    Width = 10, Height = 10,
                    Background = System.Windows.Media.Brushes.White,
                    BorderBrush = System.Windows.Media.Brushes.Black,
                    BorderThickness = new System.Windows.Thickness(1),
                    IsHitTestVisible = false,
                };
                _handles.Add(b);
                HandleLayer.Children.Add(b);
            }
        }

        PositionHandles(visible: true);
    }

    /// <summary>按当前选区把四个把手摆到角上；隐藏时一并 Collapsed。</summary>
    private void PositionHandles(bool visible)
    {
        var sel = new Rect(_selection.X / _scale, _selection.Y / _scale,
            _selection.Width / _scale, _selection.Height / _scale);

        var corners = new[]
        {
            new Point(sel.X, sel.Y),
            new Point(sel.Right, sel.Y),
            new Point(sel.X, sel.Bottom),
            new Point(sel.Right, sel.Bottom),
        };

        for (var i = 0; i < _handles.Count && i < corners.Length; i++)
        {
            var h = _handles[i];
            h.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (!visible) continue;
            Canvas.SetLeft(h, corners[i].X - 5);
            Canvas.SetTop(h, corners[i].Y - 5);
        }
    }

    /// <summary>丢弃当前选区，回到「整屏压暗、没有洞」的初始画面。</summary>
    private void ResetSelection()
    {
        _selection = default;
        Sel.Visibility = Visibility.Collapsed;
        SizeTag.Visibility = Visibility.Collapsed;
        // v0.3.2：复位时把手也要一起藏起来。
        PositionHandles(visible: false);
        Dim.Data = new RectangleGeometry(
            new Rect(0, 0, _frozen.PixelWidth / _scale, _frozen.PixelHeight / _scale));
    }

    private void Commit()
    {
        // _selection 已经是裁过边界的物理像素矩形，CroppedBitmap 不会再越界。
        var result = new CroppedBitmap(_frozen, _selection);
        result.Freeze();
        _result = result;
        Log.Debug($"选区 {_selection.X},{_selection.Y} {_selection.Width}x{_selection.Height}px");
        Close();
    }

    private void Cancel()
    {
        _result = null;
        Close();
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel();
        }
        else if (e.Key == Key.Enter && SelectionMath.IsUsable(_selection))
        {
            e.Handled = true;
            Commit();
        }
    }
}

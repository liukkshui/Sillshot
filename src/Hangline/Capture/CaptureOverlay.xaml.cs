using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hangline.Core;
using Hangline.Diagnostics;
using Hangline.Interop;

namespace Hangline.Capture;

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

    /// <summary>虚拟屏左上角的屏幕物理像素坐标；<see cref="ShowDialogAndSelect"/> 用它把相对选区换成绝对坐标。</summary>
    private readonly int _originX;
    private readonly int _originY;

    private bool _dragging;
    private Point _startPx;
    private Int32Rect _selection;
    private BitmapSource? _result;

    /// <summary>本模式只返回选区矩形，不返回裁剪位图（v0.4.0 长截图用）。</summary>
    private bool _selectionOnly;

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

    /// <summary>
    /// 只做框选、返回选中的**物理像素矩形**（v0.4.0 长截图需要它来定位抓帧区域）。
    /// 取消返回 null。裁剪位图本身不用返回——长截图会自己连续抓帧。
    ///
    /// 返回的是**屏幕绝对物理像素**：_selection 相对冻结帧原点（= 虚拟屏左上角），
    /// 这里把构造时拿到的 originX/originY 加回去。直接交相对偏移给 FrameGrabber 会在
    /// 多屏负坐标下抓错区域。
    /// </summary>
    public Int32Rect? ShowDialogAndSelect()
    {
        _result = null;
        _selectionOnly = true;
        ShowDialog();
        _selectionOnly = false;
        if (_result is null) return null;
        return new Int32Rect(
            _selection.X + _originX, _selection.Y + _originY, _selection.Width, _selection.Height);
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
        _startPx = ToPx(e.GetPosition(Root));
        // 新的一次拖选从空白开始，不沿用上一次留下的框（包括空拖之后残留的）。
        ResetSelection();
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        // 左键还必须真的按着：鼠标捕获可能已经丢了（Alt+Tab、别的窗口 SetCapture、UAC 弹窗），
        // 只信 _dragging 的话选区会跟着不按键的光标跑，下一次零星的松开还会提交出一个假矩形。
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed) return;
        UpdateSelection(e.GetPosition(Root));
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
        if (!SelectionMath.IsUsable(_selection))
        {
            // 空拖/误点：只有 Esc 和右键能取消整个截图，这里留在覆盖层里等下一次拖。
            ResetSelection();
            return;
        }
        Commit();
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

    /// <summary>丢弃当前选区，回到「整屏压暗、没有洞」的初始画面。</summary>
    private void ResetSelection()
    {
        _selection = default;
        Sel.Visibility = Visibility.Collapsed;
        SizeTag.Visibility = Visibility.Collapsed;
        Dim.Data = new RectangleGeometry(
            new Rect(0, 0, _frozen.PixelWidth / _scale, _frozen.PixelHeight / _scale));
    }

    private void Commit()
    {
        // _selection 已经是裁过边界的物理像素矩形，CroppedBitmap 不会再越界。
        var result = new CroppedBitmap(_frozen, _selection);
        result.Freeze();

        if (_selectionOnly)
        {
            // 只留下选区的坐标供调用方读取；_result 置一个非 null 标记表示"用户确认了"。
            _result = result;
            Close();
            return;
        }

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

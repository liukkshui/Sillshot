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
    /// <summary>嗅探探测的节流间隔（毫秒）。Probe 是 UIA 调用，很贵，不能每个 MouseMove 都跑。</summary>
    private const int ProbeIntervalMs = 50;

    /// <summary>判定「单击」的位移阈值（物理像素）：小于它才算单击，否则算拖框。</summary>
    private const int ClickSlopPx = 4;

    /// <summary>
    /// 嗅探区域占冻结帧面积的上限比例：超过就当没命中。
    ///
    /// 为什么需要它（实测）：UIA 的 <c>FromPoint</c> 按 Z 序命中，某些宿主窗口的
    /// 根 <c>Group</c> 会返回**几乎整屏**的矩形（实测 1920x1020 / 94%）。
    /// 那种「区域」单击一下等于截整屏 —— 用户本来只是想截某个窗口，结果拿到全屏，
    /// 体验是负的。宁可当没命中（让他自己拖），也不要给一个看似聪明实则碍事的框。
    /// 0.8 这个值：正常窗口即便最大化也占不满 80%（任务栏、标题、留白会吃掉一截）。
    /// </summary>
    private const double MaxSniffAreaRatio = 0.8;

    /// <summary>单次探测的耗时上限（毫秒）：超过就视为「这次探测没用」，当没命中。</summary>
    private const int ProbeBudgetMs = 12;

    /// <summary>连续多少次超预算就彻底停用嗅探（本次覆盖层生命周期内）。</summary>
    private const int ProbeSlowLimit = 5;

    private readonly BitmapSource _frozen;
    private readonly double _scale;
    private readonly int _originX;
    private readonly int _originY;
    private bool _dragging;
    private Point _startPx;
    private Int32Rect _selection;

    /// <summary>按下时的位置（物理像素），用于在抬起时区分「单击」与「拖框」。</summary>
    private Point _downPx;

    /// <summary>嗅探到的区域（物理像素，相对冻结帧左上角）。null = 当前没命中。</summary>
    private Int32Rect? _sniffed;

    /// <summary>
    /// 按下左键**瞬间**的嗅探框（按下会清掉高亮，但单击采纳要用按下前看到的那个）。
    /// 只为「按下→抬起位移小于 ClickSlopPx」这条单击路径服务。
    /// </summary>
    private Int32Rect? _downSniffed;

    /// <summary>上次探测的时间戳（毫秒），用于 50ms 节流。</summary>
    private long _lastProbeTick;

    /// <summary>连续超预算的探测次数；一次正常就清零。</summary>
    private int _probeSlowCount;

    /// <summary>嗅探是否已在本次覆盖层里停用（宿主太慢时退回纯手拖，见 ProbeSlowLimit）。</summary>
    private bool _probeDisabled;

    /// <summary>本模式只返回选区矩形（物理像素，绝对屏幕坐标），不返回裁剪位图。</summary>
    private bool _selectionOnly;
    private BitmapSource? _result;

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
    /// 只做框选、返回选中的**屏幕绝对物理像素矩形**（v0.4.0 长截图用它定位抓帧区域）。
    /// 取消返回 null。
    /// </summary>
    public Int32Rect? ShowDialogAndSelect()
    {
        _result = null;
        _selectionOnly = true;
        ShowDialog();
        _selectionOnly = false;
        if (_result is null) return null;

        // _selection 是相对冻结帧（虚拟屏左上角）的坐标，必须加上原点才是屏幕绝对坐标。
        return new Int32Rect(
            _selection.X + _originX,
            _selection.Y + _originY,
            _selection.Width,
            _selection.Height);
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
        // 记下按下点：抬起时靠它判断「单击」还是「拖框」。不能用选区尺寸判断——
        // 用户可能点在嗅探框里只挪了 2px，那时选区几乎为零，会把单击误判成空拖。
        _downPx = _startPx;
        // 记下按下前看到的嗅探框：紧接着的 SetSniffed(null) 会把 _sniffed 清掉，
        // 而单击采纳要用的正是用户按下时看到的那个框。
        _downSniffed = _sniffed;
        // 进入拖动前清掉嗅探高亮，否则拖框时黄框还挂着。
        SetSniffed(null);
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
        if (!_dragging || e.LeftButton != MouseButtonState.Pressed)
        {
            // 不在拖动中才探测：拖动时探测会跟着鼠标乱闪，而且拖框要的精度比嗅探高。
            // 走这个分支却还挂着 _dragging，说明左键已经松了（鼠标捕获丢了），
            // 这次拖作废——顺手清掉按下时记下的嗅探框，免得之后零星的松开把它当成单击采纳。
            if (_dragging) _downSniffed = null;
            ProbeUnderCursor(e.GetPosition(Root));
            return;
        }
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
        var adopt = IsClick(e.GetPosition(Root)) ? _downSniffed : null;
        _downSniffed = null;
        // 收尾也要更新：消息队列可能把最后一次 move 合并掉，只按 up 的位置重新算一遍。
        UpdateSelection(e.GetPosition(Root));
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (!SelectionMath.IsUsable(_selection))
        {
            // 空拖：如果刚才是「单击」（位移小于 ClickSlopPx）且按下时有嗅探框，就采纳它，
            // 一次点击直接截图，不必再拖边框；Shift 锁正方形对他不适用（嗅探区域是控件边界）。
            if (adopt is not null)
            {
                _selection = adopt.Value;
                Commit();
                return;
            }

            // 真的是空拖/误点：只有 Esc 和右键能取消整个截图，这里留在覆盖层里等下一次拖。
            ResetSelection();
            return;
        }
        Commit();
    }

    /// <summary>抬起点距按下点是否小于 <see cref="ClickSlopPx"/>（物理像素），即「单击」而非拖框。</summary>
    private bool IsClick(Point dip)
    {
        var px = ToPx(dip);
        var dx = px.X - _downPx.X;
        var dy = px.Y - _downPx.Y;
        return dx * dx + dy * dy < ClickSlopPx * ClickSlopPx;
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

    /// <summary>物理像素 → DIP。画布上的元素与几何都活在 DIP 里。</summary>
    private Rect ToDip(Int32Rect px) => new(
        px.X / _scale, px.Y / _scale, px.Width / _scale, px.Height / _scale);

    /// <summary>
    /// 重画暗幕：优先给手拖选区挖洞，其次给嗅探框挖洞，都没有就整屏压暗。
    ///
    /// 为什么要给嗅探框也挖洞：有了洞，框内那块的冻结帧保持原样亮着，用户才能看清
    /// 「要截的这块内容长什么样」再决定点不点。只靠 Canvas 里元素的前后顺序做不到这件事
    /// —— 暗幕盖不盖由 <c>Dim.Data</c> 的几何决定，与谁先谁后无关。
    ///
    /// 拖动中 <c>_sniffed</c> 恒为 null（按下即清空、拖动中不探测），所以拖框路径与 v0.4.0 完全一致。
    /// </summary>
    private void RenderDim()
    {
        var outer = new RectangleGeometry(
            new Rect(0, 0, _frozen.PixelWidth / _scale, _frozen.PixelHeight / _scale));

        var hole = SelectionMath.IsUsable(_selection) ? _selection : _sniffed;
        Dim.Data = hole is null ? outer : outer.WithHole(ToDip(hole.Value));
    }

    /// <summary>
    /// 光标处的控件探测（节流 50ms）。命中则把相对覆盖层的物理像素矩形存进 _sniffed。
    ///
    /// 坐标链路：鼠标给的是**相对窗口的 DIP**，<c>ToPx</c> 换成相对冻结帧的物理像素，
    /// 再加上 <c>_originX/_originY</c> 才是 <see cref="WindowSniffer.Probe"/> 要的
    /// **屏幕绝对物理像素**。这里没有第三条换算路径——只是复用既有的 <c>ToPx</c> 与原点。
    /// </summary>
    private void ProbeUnderCursor(Point dip)
    {
        // 长截图选区模式（ShowDialogAndSelect）的语义是「用户自己框」，自动嗅探会误导用户
        // 去采纳一块他没确认的区域，所以这种模式下直接跳过探测。
        if (_selectionOnly) return;

        // 已在这个覆盖层里停用：别再拿 UIA 去打慢宿主。
        if (_probeDisabled) return;

        // 节流必须在 Probe 之前：UIA 调用很贵，不能每来一个 MouseMove 都跑。
        var now = Environment.TickCount64;
        if (now - _lastProbeTick < ProbeIntervalMs) return;
        _lastProbeTick = now;

        var px = ToPx(dip);
        var screenX = (int)Math.Round(px.X + _originX);
        var screenY = (int)Math.Round(px.Y + _originY);

        // Probe 是**跨进程同步调用**，50ms 节流只限频率、不改单次耗时：宿主卡死时
        // FromPoint 可能阻塞数百毫秒，表现为「一移光标就卡」。这里给单次探测记时，
        // 超预算就丢弃结果（不能改成异步/后台线程：UIA 客户端对象是 apartment-bound 的）。
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var hit = WindowSniffer.Probe(screenX, screenY, Environment.ProcessId);
        sw.Stop();

        if (sw.ElapsedMilliseconds > ProbeBudgetMs)
        {
            // 慢探测的结果可能是「很久以前的坐标对应的控件」，采信它会让黄框乱跳，直接当没命中。
            // 注意：这里**不**每次超预算都 SetSniffed(null)——那本身又是一次全屏暗幕重绘，
            // 慢宿主下等于每次移动都重建一次几何。只在真正停用时清一次。
            if (++_probeSlowCount >= ProbeSlowLimit)
            {
                _probeDisabled = true;
                Log.Debug($"嗅探连续 {ProbeSlowLimit} 次超 {ProbeBudgetMs}ms，已停用本次覆盖层的自动嗅探");
                SetSniffed(null);
            }
            return;
        }
        _probeSlowCount = 0;   // 这次正常，清零

        if (hit is null)
        {
            // v0.5.1 诊断：嗅探没命中时把原因记下来（节流后频率很低，不会刷日志）。
            // 没有这行就只能靠猜——"黄框不出现"可能是没找到窗口、也可能是被过滤了。
            if (WindowSniffer.LastRejectReason is { } reason)
            {
                Log.Debug($"嗅探未命中 @{screenX},{screenY}: {reason}");
            }
            SetSniffed(null);
            return;
        }

        // 屏幕绝对坐标 → 相对冻结帧。再夹进冻结帧范围：控件可能跨出冻结帧（比屏幕大、
        // 或者在另一块屏上），不夹的话 CroppedBitmap 会越界。
        var rel = new Int32Rect(
            hit.Value.X - _originX,
            hit.Value.Y - _originY,
            hit.Value.Width,
            hit.Value.Height);
        rel = SelectionMath.Clamp(rel, _frozen.PixelWidth, _frozen.PixelHeight);
        if (!SelectionMath.IsUsable(rel))
        {
            // 被夹成 0 宽/0 高（完全在冻结帧外），当没命中。
            SetSniffed(null);
            return;
        }

        // 面积兜底：命中几乎整屏的容器控件时当没命中（见 MaxSniffAreaRatio 的说明）。
        var frozenArea = (double)_frozen.PixelWidth * _frozen.PixelHeight;
        var sniffArea = (double)rel.Width * rel.Height;
        if (frozenArea > 0 && sniffArea / frozenArea > MaxSniffAreaRatio)
        {
            SetSniffed(null);
            return;
        }

        SetSniffed(rel, SniffLabelOf(hit.Value));
    }

    /// <summary>嗅探标签里的名字：控件 Name 优先；没有名字就退回控件类型名（去掉 <c>ControlType.</c> 前缀）。</summary>
    private static string SniffLabelOf(SniffedRegion hit)
    {
        if (!string.IsNullOrWhiteSpace(hit.Label)) return hit.Label.Trim();

        var type = hit.ControlTypeName;
        const string prefix = "ControlType.";
        if (type.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) type = type[prefix.Length..];
        return type;
    }

    /// <summary>
    /// 采纳（或清空）嗅探高亮：存值 → 显示/隐藏 <c>SniffBox</c> 与 <c>SniffTag</c> →
    /// 按 <c>_scale</c> 换算成 DIP 摆放。这是 px→DIP 的既有边界，不引入新的换算路径。
    /// 单击采纳与 Enter 提交都读 <c>_sniffed</c>，所以这里是嗅探状态的唯一出口。
    /// </summary>
    /// <param name="region">相对冻结帧的物理像素矩形；null = 清空。</param>
    /// <param name="label">标签里的名字，空串时只写尺寸。</param>
    private void SetSniffed(Int32Rect? region, string label = "")
    {
        // 已经是「没有嗅探框」的状态时直接返回：否则每次鼠标移动都会重建整屏
        // RectangleGeometry 并赋给 Dim.Data，等于以 ~20Hz 的频率做全屏暗幕重绘（实测悬停桌面时白烧 CPU）。
        // 注意早退条件必须是「两个都 null」——_sniffed 有值而新 region 为 null 时仍要走完整路径把框清掉。
        if (region is null && _sniffed is null) return;

        _sniffed = region;

        if (region is null)
        {
            SniffBox.Visibility = Visibility.Collapsed;
            SniffTag.Visibility = Visibility.Collapsed;
            // 没嗅探框了，暗幕相应恢复成「要么挖手拖选区、要么整屏压暗」。
            RenderDim();
            return;
        }

        var px = region.Value;
        var dip = ToDip(px);

        SniffBox.Visibility = Visibility.Visible;
        SniffBox.Width = dip.Width;
        SniffBox.Height = dip.Height;
        Canvas.SetLeft(SniffBox, dip.X);
        Canvas.SetTop(SniffBox, dip.Y);

        // 沿用既有「宽 × 高」格式（与 SizeTag 一致），名字后面接一个空格。
        var size = $"{px.Width} × {px.Height}";
        SniffText.Text = label.Length == 0 ? size : $"{label} {size}";
        SniffTag.Visibility = Visibility.Visible;
        Canvas.SetLeft(SniffTag, Math.Max(0, dip.X));
        // 标签默认放框上方（与 SizeTag 相同的 26px 偏移）；框贴着屏幕顶时翻进框内顶部，
        // 免得标签跑出屏幕看不见。
        var tagTop = dip.Y - 26;
        Canvas.SetTop(SniffTag, tagTop < 0 ? Math.Max(0, dip.Y + 2) : tagTop);

        // 暗幕给嗅探框挖洞：框内保持原样亮着，才能判断要不要截这块。
        RenderDim();
    }

    private void RenderSelection()
    {
        // 物理像素 → DIP。画布上的所有元素都活在 DIP 里。
        var sel = ToDip(_selection);

        Sel.Visibility = Visibility.Visible;
        Sel.Width = sel.Width;
        Sel.Height = sel.Height;
        Canvas.SetLeft(Sel, sel.X);
        Canvas.SetTop(Sel, sel.Y);

        // 暗幕用 EvenOdd 在整屏矩形里挖掉选区：洞里的冻结帧保持原样，洞外压暗。
        RenderDim();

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
        // 只清选区：_sniffed 不动（Alt+Tab 回来后用户还想用那个黄框）。
        RenderDim();
    }

    private void Commit()
    {
        // _selection 已经是裁过边界的物理像素矩形，CroppedBitmap 不会再越界。
        var result = new CroppedBitmap(_frozen, _selection);
        result.Freeze();
        _result = result;

        // 长截图模式只把 _result 当作「用户已确认」的信号，真正的返回值是 ShowDialogAndSelect
        // 换算出的屏幕绝对矩形；这里除了日志分支外与普通截图路径完全一致。
        if (_selectionOnly)
            Log.Debug($"长截图选区 {_selection.X},{_selection.Y} {_selection.Width}x{_selection.Height}px");
        else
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
        else if (e.Key == Key.Enter)
        {
            // 有手拖的选区优先（用户明确框过的比悬停命中的更可信）；
            // 没有就采纳嗅探框，这样「悬停 → 直接 Enter」也能截，不用先点一下。
            if (SelectionMath.IsUsable(_selection))
            {
                e.Handled = true;
                Commit();
            }
            else if (_sniffed is not null)
            {
                e.Handled = true;
                _selection = _sniffed.Value;
                Commit();
            }
        }
    }
}

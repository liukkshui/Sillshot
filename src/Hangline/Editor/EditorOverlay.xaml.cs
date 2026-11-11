namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Hangline.Core;
using Hangline.Diagnostics;
using Hangline.Services;

/// <summary>编辑器当前选中的标注工具。</summary>
public enum EditorTool
{
    None,

    /// <summary>
    /// 选择工具（v0.5.0 阶段四）：**不产生新标注**，只操作已有标注
    /// （命中 / 拖动平移 / 框选 / Shift 加选 / Delete 删除）。
    /// 排在所有绘制工具之前——它是「先选再改」的入口，常规截图工具条也把它放第一位。
    /// </summary>
    Select,

    Rect,
    Arrow,
    Pen,
    Mosaic,
    Text,
    SerialNumber,

    // ---- v0.4.1 形状族（Task 4）：新工具走 ShapeAnnotation，旧 Rect 保留 ----
    Shape,        // 圆角矩形（ShapeAnnotation + ShapeKind.Rectangle）
    Ellipse,
    Diamond,
    Bubble,

    // ---- v0.4.1 高亮族（Task 5）----
    Highlight,    // 矩形高亮（聚光灯语义，矩形洞）
    Spotlight,    // 聚光灯（聚光灯语义，椭圆洞）
    PenHighlight, // 画笔高亮（Task 11 补齐）：涂抹轨迹带保持明亮、其余压暗

    // ---- v0.4.1 擦除族（Task 6）----
    RectEraser,   // 矩形擦除：拖框，框内标注失效
    PenEraser,    // 画笔擦除：涂抹，经过的标注失效

    // ---- v0.4.1 滤镜族（Task 7）----
    RectFilter,   // 矩形滤镜：拖框，整块施加当前滤镜种类
    PenFilter,    // 画笔滤镜：涂抹，轨迹上施加当前滤镜种类

    // ---- v0.4.1 说明性标注族（Task 8）----
    // 注意：`Bubble` 这个枚举名**已被 Task 4 的思考气泡占用**（ShapeAnnotation + ShapeKind.ThoughtBubble），
    // 不能再复用来做对话气泡，否则会把既有工具的含义偷换掉。对话气泡单独叫 ChatBubble。
    ChatBubble,   // 对话气泡：拖出椭圆主体，尾巴在底部居中、尖朝下
    Bracket,      // 括号包注：拖框，左右两侧各一个「⌐」

    // ---- v0.4.1 测量族（Task 9）----
    // 注意：这两个工具**不是**图形标注，数值由 Core 的 Measurement 换算，
    // 标签位置也由 Core 算（DistanceLabelAnchor / AngleLabelAnchor），UI 层只负责画。
    Distance,     // 测距：拖一条线，中点上方（陡线则右侧）贴长度标签
    Angle,        // 测角：**两段拖拽**——先拖一条臂，再拖另一条臂

    // ---- v0.4.1 放大镜族（Task 10）----
    Magnifier,    // 放大镜：从圆心往外拖出镜片半径，镜片内是放大后的像素
    Watermark,    // 水印：**单击即放置**（铺满整图，不需要拖）
}

/// <summary>
/// 截图后的全屏编辑器（v0.3.2 微信风格）。
///
/// 与上一版「右下角悬浮窗」的区别：
/// - **全屏铺开**，图片等比放大到整个屏幕，一进来就能画；
/// - 底部一条工具条（图标 + 颜色 + ✓/✗），不在图上挡东西；
/// - 马赛克是**涂抹式**：选马赛克后按住鼠标涂，涂过的地方才块化；
/// - 六种颜色可选，新画的标注用当前颜色。
///
/// 所有标注都是**指令对象**（<see cref="Annotation"/>），存进 <see cref="UndoStack{T}"/>；
/// 确认时把原图 + 全部标注烘焙成一张新位图返回。
/// </summary>
public partial class EditorOverlay : Window
{
    private readonly BitmapSource _source;
    private readonly UndoStack<Annotation> _annotations = new();

    /// <summary>
    /// 源图快照（v0.5.1），供**马赛克预览**取平均色与**橡皮擦预览**露出原图。
    ///
    /// 为什么集中成一个对象：两条预览路径都要读原图像素，而
    /// <c>BitmapSource.CopyPixels</c> 是整图级别的成本。一次涂抹会产生上千个块，
    /// 逐块 CopyPixels 会卡死，所以进来时转一次、两边共用。
    ///
    /// 惰性初始化：只有真的用了马赛克/橡皮才转，不做无谓开销。
    /// 为 null 表示转不出来（内存不足、格式异常）——两条预览都会各自退回占位画法。
    /// </summary>
    private SourceFrame? _frame;

    private EditorTool _tool = EditorTool.None;
    private BitmapSource? _result;

    private Point _dragStart;
    private bool _dragging;
    private List<Vec2>? _penPoints;
    private List<Vec2>? _mosaicPoints;
    private List<Vec2>? _penEraserPoints;
    private List<Vec2>? _penFilterPoints;
    private List<Vec2>? _penHighlightPoints;

    /// <summary>当前标注颜色（微信式色板）。</summary>
    private Color _color = Color.FromRgb(0xED, 0x4B, 0x4B);

    /// <summary>涂抹马赛克的笔刷半径（图像像素）。</summary>
    private const double MosaicRadius = 14;

    /// <summary>
    /// 马赛克**强度**（0..1，v0.5.1 Task 3）。
    ///
    /// 为什么改成强度而不是直接写块大小：块大小原本硬编码 9，与滤镜族
    /// （<see cref="ImageFilters.MosaicBlockSize"/> 由 strength 推导）用了两套口径——
    /// 用户把滤镜强度调到 0.5 得到块 10，涂马赛克却拿到块 9，两种"马赛克"看起来不一样。
    /// 现在统一走 <see cref="ImageFilters.MosaicBlockSize"/>，块大小只有一个来源。
    ///
    /// 取 0.5 的理由：<c>round(2 + 0.5*16) = 10</c>，与 Snow Shot 滤镜默认强度下的块径对齐，
    /// 也接近旧的 9（观感不跳变）。
    /// </summary>
    private const double MosaicStrength = 0.5;

    /// <summary>
    /// 马赛克块大小（图像像素，v0.5.1 Task 3）。
    ///
    /// 由 <see cref="MosaicStrength"/> 经 <see cref="ImageFilters.MosaicBlockSize"/> **推导**，
    /// 与矩形/画笔滤镜的块划分同源。默认值 = <c>max(2, round(2 + 0.5*16))</c> = 10。
    ///
    /// 用 <c>static readonly</c> 而不是 <c>const</c>：<see cref="ImageFilters.MosaicBlockSize"/>
    /// 要做 NaN/上下限夹取，不是编译期常量。硬写一个 9 或 10 的字面量就会在下一次调强度时
    /// 静默失配——正是「两种马赛克看起来不一样」这类 bug 的来源。
    /// 它只出现在运行时表达式里（构造标注、算预览块），不需要编译期常量性。
    /// </summary>
    private static readonly int MosaicBlock = ImageFilters.MosaicBlockSize(MosaicStrength);

    /// <summary>
    /// 画笔擦除的笔刷**半径**（图像像素）。
    ///
    /// ⚠ 半径 vs 线宽：本项目的橡皮用「半径」建模，实际线宽恒为 <c>2 × 半径</c>
    /// （见 <see cref="PenEraserAnnotation.Render"/> 与预览里的
    /// <c>2 * PenEraserRadius * scale</c>）。源码 <c>SnowCanvasBrushEraserStyle::strokeWidth</c>
    /// 是**线宽（直径）**口径，默认 30.0 —— 所以这块要对齐的半径是
    /// <c>30 / 2 = 15</c>（旧值 18 对应线宽 36，是错的）。
    /// </summary>
    private const double PenEraserRadius = 15;

    /// <summary>画笔滤镜的笔刷半径（图像像素）。与马赛克同宽，覆盖范围看起来一致。</summary>
    private const double PenFilterRadius = 14;

    /// <summary>
    /// 画笔高亮的笔刷半径（图像像素，v0.4.1 Task 11）：沿用 <see cref="MosaicRadius"/>
    /// （14）。与马赛克/画笔滤镜同宽，用户对这三条带的观感一致。
    /// </summary>
    private const double PenHighlightRadius = MosaicRadius;

    /// <summary>
    /// 滤镜强度（v0.4.1 Task 7）：**不做 UI，固定值**。
    /// **v0.5.0 对齐 Snow Shot**：源码 <c>SnowCanvasFilterStyle::strength</c>
    /// 默认 0.5（旧值 0.6 是错的）。
    /// </summary>
    private const double FilterStrength = 0.5;

    /// <summary>
    /// 测量类工具的最小有效长度（图像像素，v0.4.1 Task 9）。
    ///
    /// 测距/测角的 <see cref="Annotation.Bounds"/> 都带外扩（20 / 40 px），
    /// 宽高恒 >= 3，<c>PushIfMeaningful</c> 那条「太小的误点」判据对它们失效。
    /// 所以这两个工具改用**真实臂长**当判据：小于 3 像素的一抖手不算量到了东西。
    /// </summary>
    private const double MinMeasureLengthPx = 3;

    /// <summary>当前选中的滤镜种类（工具条的「滤镜种类」循环按钮切换）。</summary>
    private FilterKind _filterKind = FilterKind.Mosaic;

    /// <summary>
    /// 当前箭头头型（v0.4.1 Task 11）：工具条的「头型」循环按钮切换。
    /// **只影响之后新画的箭头**；已提交的箭头各自记住自己的头型（撤销语义不变）。
    /// </summary>
    private ArrowheadKind _arrowhead = ArrowheadKind.Arrow;

    /// <summary>
    /// 当前箭头线型（v0.4.1 Task 11）：工具条的「线型」循环按钮切换。
    /// 同样只影响之后新画的箭头。
    /// </summary>
    private StrokeStyle _strokeStyle = StrokeStyle.Solid;

    /// <summary>
    /// 当前箭头形态（v0.5.0）：直线 / 曲线 / 折线，工具条「形态」按钮的二级菜单切换。
    /// 与头型、线型是两个独立维度——曲线箭头也可以带菱形头。
    /// 只影响之后新画的箭头。
    /// </summary>
    private ArrowType _arrowType = ArrowType.Straight;

    // ---------------- v0.5.0 阶段四：Select 选中工具的状态 ----------------

    /// <summary>
    /// 当前选中的标注下标（<see cref="UndoStack{T}.Snapshot"/> 的下标）。-1 = 没选中。
    ///
    /// **单选语义**：本阶段只维护一个下标。<see cref="_selectedIndices"/> 是为后续多选
    /// 预留的容器，目前始终与它保持同步（要么空、要么恰好含这一个下标）。
    /// </summary>
    private int _selectedIndex = -1;

    /// <summary>
    /// 多选集合（v0.5.0 阶段四预留）。Shift 点击维护它；目前所有操作都以
    /// 单选 <see cref="_selectedIndex"/> 为主线，多选的**批量编辑**留 TODO。
    /// </summary>
    private readonly HashSet<int> _selectedIndices = new();

    /// <summary>按下点命中的缩放手柄（没命中为 null）。本阶段手柄只画不缩放。</summary>
    private SelectionHandle? _activeHandle;

    /// <summary>按下时的**原图像素**坐标（拖动的起点，所有位移都相对它算）。</summary>
    private Vec2 _dragStartImage;

    /// <summary>
    /// 拖动平移的累计位移（原图像素，已含吸附修正）。
    /// 拖动过程中只用于**预览**，松手才 Translate 一次提交——保证一步撤销。
    /// </summary>
    private Vec2 _dragDelta;

    /// <summary>框选起点（**原图像素**坐标）；null = 当前不在框选。</summary>
    private Vec2? _marqueeStart;

    /// <summary>框选终点（原图像素坐标），与 <see cref="_marqueeStart"/> 成对使用。</summary>
    private Vec2 _marqueeEnd;

    /// <summary>
    /// 本次框选是否**追加**到已有选择（Shift 拖框）。false = 覆盖式框选。
    /// </summary>
    private bool _marqueeAdditive;

    /// <summary>拖动中吸附算出的参考线（原图像素坐标），由 <see cref="RedrawInk"/> 画出来。</summary>
    private IReadOnlyList<SnapGuide> _snapGuides = Array.Empty<SnapGuide>();

    /// <summary>
    /// 吸附配置。**默认关闭**（与 <see cref="SnapConfig.Enabled"/> 的源码默认一致）：
    /// 打开会让既有拖动手感变化，用户会以为"标注粘住了"。留着开关供后续做 UI。
    /// </summary>
    private readonly SnapConfig _snapConfig = new();

    /// <summary>选中框的描边色（浅蓝，与红色标注区分开，避免被当成新画的框）。</summary>
    private static readonly Color SelectionStrokeColor = Color.FromRgb(0x3E, 0x9B, 0xF0);

    /// <summary>手柄描边色（深色，压在白色填充上有对比）。</summary>
    private static readonly Color HandleStrokeColor = Color.FromRgb(0x1C, 0x1C, 0x22);

    /// <summary>
    /// 当前文字字号（v0.4.1 Task 8）：工具条 A- / A+ 调整，夹在
    /// <see cref="TextAnnotation.MinFontSize"/>~<see cref="TextAnnotation.MaxFontSize"/>。
    /// 只影响之后新输入的文字；已提交的文字各自记住自己的字号（撤销语义不变）。
    ///
    /// **v0.5.0 对齐 Snow Shot**：初值改为源码默认 30.0（旧值 20 是错的）。
    /// </summary>
    private double _fontSize = TextAnnotation.DefaultFontSize;

    /// <summary>字号每次增减的步长。</summary>
    private const double FontSizeStep = 2;

    /// <summary>
    /// 序号徽章的直径（图像像素）。**v0.5.0**：字号改为源码绝对值 24
    /// （见 <see cref="SerialNumberAnnotation.DefaultFontSize"/>），直径随之放大到 40，
    /// 否则 24 号字会顶出 28 直径的圆框（旧值 28 配的是「直径×0.5=14 号字」）。
    /// </summary>
    private const double SerialDiameter = SerialNumberAnnotation.DefaultDiameter;

    /// <summary>聚光灯/高亮的暗幕不透明度（0=不压暗，1=纯黑）。</summary>
    private const double SpotlightOpacity = 0.64;

    /// <summary>
    /// 测距当前单位（v0.4.1 Task 9）：工具条的「单位」循环按钮轮换。
    /// 只走 <see cref="Measurement.UiDistanceUnits"/> 这 4 种（px/cm/mm/in）——
    /// 其余 5 种（m/km/µm/pt/ft）在 <see cref="Measurement"/> 里完整可用，但**不进 UI**。
    /// 只影响之后新画的测距；已提交的测距各自记住自己的单位（撤销语义不变）。
    ///
    /// **v0.5.0 对齐 Snow Shot**：源码 <c>SnowCanvasDistanceStyle::unit</c> 默认
    /// <c>Cm</c>（旧值 <c>Px</c> 是错的）。⚠ 这让用户第一次拉测距线看到的是「厘米」
    /// 而不是「像素」——刻意对齐源码的行为，不是 bug。
    /// </summary>
    private DistanceUnit _distanceUnit = DistanceUnit.Cm;

    /// <summary>
    /// 测角的「第一段拖拽」结果（顶点 + 第一条臂），等第二段拖拽来了才成标注。
    ///
    /// 为什么测角要**两段拖拽**而测距只要一段：一个角度需要顶点 + 两条臂，
    /// 一次拖拽只能给出两个点（顶点 + 一条臂）。简报的构造签名
    /// <c>AngleAnnotation(vertex, a, b, …)</c> 也是三个点。
    /// 第一段拖完后先把顶点与第一臂留住，第二段拖拽落点即第二臂端点。
    /// </summary>
    private Vec2? _angleVertexPx;
    private Vec2? _angleArmPx;

    // ---------------- v0.4.1 放大镜族（Task 10）-------------

    /// <summary>
    /// 水印的默认文字（简报指定「仅供内部使用」，且**不弹输入框**）。
    /// 换成可编辑文字需要一条输入 UI + 撤销语义的配合，本任务不做（见报告）。
    /// </summary>
    private const string DefaultWatermarkText = "仅供内部使用";

    /// <summary>
    /// 水印颜色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasWatermarkConfig::color</c> 默认纯黑 <c>(0,0,0,255)</c>。
    /// </summary>
    private static readonly Color WatermarkColor = Color.FromRgb(0x00, 0x00, 0x00);

    /// <summary>
    /// 水印字号（原图像素）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasWatermarkConfig::fontSize</c> 默认 16.0（旧值 28 是错的）。
    /// </summary>
    private const double WatermarkFontSize = 16;

    /// <summary>
    /// 水印不透明度。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasWatermarkConfig::opacity</c> 默认 0.16（旧值 0.28 是错的）。
    /// </summary>
    private const double WatermarkOpacity = 0.16;

    /// <summary>
    /// 水印横向间距（原图像素）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasWatermarkConfig::gap</c> 默认 56.0（单一 gap，旧值 200 是错的）。
    /// </summary>
    private const double WatermarkStepX = 56;

    /// <summary>
    /// 水印纵向间距（原图像素）。源码 <c>gap</c> 是单一值，横向纵向同取 56
    /// （旧值 120 是错的）。落点数受 <see cref="WatermarkAnnotation.MaxTiles"/>
    /// 的 400 上限保护，小间距不会把图糊死。
    /// </summary>
    private const double WatermarkStepY = 56;

    /// <summary>
    /// 水印斜向角度（度）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasWatermarkConfig::angle</c> 默认 30.0（旧值 -45 是错的）。
    /// </summary>
    private const double WatermarkAngle = 30;

    /// <summary>放大镜半径下限（原图像素）：太小镜片里挤不下内容。</summary>
    private const double MinMagnifierRadius = MagnifierAnnotation.MinRadius;

    /// <summary>放大镜半径上限：太大等于盖住整图，用户反而看不出放大了哪块。</summary>
    private const double MaxMagnifierRadius = 400;

    /// <summary>放大镜默认倍数（工具条暂不提供倍数调节，见报告）。</summary>
    private const double MagnifierFactor = MagnifierAnnotation.DefaultFactor;

    public EditorOverlay(BitmapSource shot)
    {
        InitializeComponent();
        _source = shot;
        Preview.Source = shot;

        // 全屏：铺满鼠标所在显示器的工作区。
        var wa = SystemParameters.WorkArea;
        Left = wa.Left;
        Top = wa.Top;
        Width = wa.Width;
        Height = wa.Height;

        // 图片区域 = 整屏可用高度（底部给工具条让出约 110 DIP）。
        CanvasHost.Margin = new Thickness(0, 0, 0, 0);
        InkLayer.Width = wa.Width;
        InkLayer.Height = wa.Height;
        InkLayer.Background = Brushes.Transparent;

        // 工具行宽度上限：屏幕宽度的 92%。留 8% 让两侧边距 + 窗口边框，
        // 否则 WrapPanel 会一路顶到屏幕边缘。用 WorkArea（已算好的真实宽度）而不是
        // 写死像素——换显示器、改缩放都会对，也符合 R3「不为工具条改造版式」。
        ToolRow.MaxWidth = Math.Max(200, wa.Width * 0.92);

        UpdateUndoButtons();
        UpdateColorSelection();
        SetFontSize(_fontSize);       // 初始化 A- / A+ 的可用状态与提示（Task 8）
        SelectDistanceUnit(_distanceUnit);  // 初始化测距单位按钮的文案与提示（Task 9）
        SelectArrowhead(_arrowhead);  // 初始化头型按钮字形与提示（Task 11）
        SelectStrokeStyle(_strokeStyle);    // 初始化线型按钮字形与提示（Task 11）
        SelectTool(EditorTool.Pen);   // 微信默认就是画笔

        Loaded += (_, _) =>
        {
            Activate();
            Focus();
            AdjustCanvasForWrappedToolbar();
        };
        PreviewKeyDown += OnPreviewKeyDown;

        InkLayer.MouseLeftButtonDown += OnInkDown;
        InkLayer.MouseMove += OnInkMove;
        InkLayer.MouseLeftButtonUp += OnInkUp;

        if (!OcrService.IsAvailable)
        {
            BtnOcr.IsEnabled = false;
            BtnOcr.ToolTip = "本机无 OCR 语言包";
        }
    }

    /// <summary>模态显示；确认返回烘焙后的位图，取消返回 null。</summary>
    public BitmapSource? ShowForEdit()
    {
        _result = null;
        ShowDialog();
        return _result;
    }

    /// <summary>
    /// 工具条折成两排时，把画布底部让出一点空间，别让工具条压住图的下缘。
    ///
    /// 为什么要判断而不是固定给 110 DIP：既有行为里 <see cref="CanvasHost"/> 的
    /// 底部 Margin 是 0（工具条浮在图上，用户已接受）。**单排时保持 0** 才是
    /// 「不改变既有行为」，否则等于顺手改了老用户看到的图片高度。
    ///
    /// 判据用 <see cref="ToolRow"/> 的**实际高度**与单排按钮高度（30 DIP，见 ToolButton
    /// 样式）比较：折行了才会比它高。必须等布局跑完才有 ActualHeight，所以只在
    /// Loaded 之后调用。
    ///
    /// 让出的高度取「工具条总高 + 底部 28 DIP 边距 + Status 文本 20 DIP」。
    /// 单排时各元素是叠在一起的，两排时多出来的那排高度正好需要这么多。
    /// </summary>
    private void AdjustCanvasForWrappedToolbar()
    {
        // 布局还没跑过（或尺寸为 NaN）时读不到有效值，别在这里瞎算。
        if (!(ToolRow.ActualHeight > 0)) return;

        const double OneRowHeight = 30;      // ToolButton 样式的 Height
        var rows = Math.Max(1, (int)Math.Round(ToolRow.ActualHeight / OneRowHeight, MidpointRounding.AwayFromZero));
        if (rows <= 1)
        {
            // 单排：保持既有行为，画布底部不让空间。
            CanvasHost.Margin = new Thickness(0, 0, 0, 0);
            return;
        }

        // 两排及以上：让出工具条实际占用的高度 + 它的底部边距 + 状态文字。
        var reserve = Toolbar.ActualHeight + 28 + 20;
        CanvasHost.Margin = new Thickness(0, 0, 0, reserve);
    }

    /// <summary>当前标注数量（供验证读取）。</summary>
    public int AnnotationCount => _annotations.Count;

    /// <summary>当前颜色（供验证读取）。</summary>
    public Color CurrentColor => _color;

    // ---------------- 工具选择 ----------------

    private void SelectTool(EditorTool tool)
    {
        _tool = tool;
        SetToolButton(ToolSelect, tool == EditorTool.Select);
        // v0.5.1：矩形/椭圆/菱形/思考气泡合并到「形状」二级菜单下的一个按钮。
        // Rect（旧实现）与 Shape（新实现）在行为上等价，都归到同一个按钮高亮。
        SetToolButton(ToolShapeMenu,
            tool is EditorTool.Rect or EditorTool.Shape or EditorTool.Ellipse
                or EditorTool.Diamond or EditorTool.Bubble);
        SetToolButton(ToolArrow, tool == EditorTool.Arrow);
        SetToolButton(ToolPen, tool == EditorTool.Pen);
        SetToolButton(ToolMosaic, tool == EditorTool.Mosaic);
        SetToolButton(ToolText, tool == EditorTool.Text);
        SetToolButton(ToolSerial, tool == EditorTool.SerialNumber);
        // v0.5.0：气泡的两个样式合并到一个按钮下。任一样式被选中时，
        // 那个合并按钮都要高亮，否则用户看不到"当前在用气泡工具"。
        // v0.5.1：思考气泡归到形状菜单（它是 ShapeAnnotation 的一种），
        // 对话气泡留在气泡按钮；两个按钮各自高亮自己的成员。
        SetToolButton(ToolBubbleMenu, tool == EditorTool.ChatBubble);
        SetToolButton(ToolHighlight, tool == EditorTool.Highlight);
        SetToolButton(ToolSpotlight, tool == EditorTool.Spotlight);
        SetToolButton(ToolRectEraser, tool == EditorTool.RectEraser);
        SetToolButton(ToolPenEraser, tool == EditorTool.PenEraser);
        SetToolButton(ToolRectFilter, tool == EditorTool.RectFilter);
        SetToolButton(ToolPenFilter, tool == EditorTool.PenFilter);
        SetToolButton(ToolBracket, tool == EditorTool.Bracket);
        SetToolButton(ToolDistance, tool == EditorTool.Distance);
        SetToolButton(ToolAngle, tool == EditorTool.Angle);
        SetToolButton(ToolMagnifier, tool == EditorTool.Magnifier);
        SetToolButton(ToolWatermark, tool == EditorTool.Watermark);
        SetToolButton(ToolPenHighlight, tool == EditorTool.PenHighlight);

        // 换工具时清掉测角的"半成品"：不然切走再切回来，会把一段陈旧的臂接上新拖拽，
        // 造出一个用户根本没画过的角。
        if (tool != EditorTool.Angle)
        {
            _angleVertexPx = null;
            _angleArmPx = null;
        }

        // 换工具时清掉选中态（v0.5.0 阶段四）：选中框/手柄属于 Select 工具，
        // 切到别的工具还留着框会让人以为"还能接着拖"。清完顺手重画一次，
        // 否则 InkLayer 上会残留上一帧的选中框和手柄（它们不是 Annotation）。
        if (tool != EditorTool.Select)
        {
            var hadSelection = _selectedIndex >= 0 || _selectedIndices.Count > 0;
            ClearSelection();
            if (hadSelection) RedrawInk(null, null);
        }

        // 马赛克 / 画笔擦除 / 画笔滤镜 / 画笔高亮用十字光标更好涂；其它用默认箭头。
        InkLayer.Cursor = tool is EditorTool.Mosaic or EditorTool.PenEraser
            or EditorTool.PenFilter or EditorTool.PenHighlight
            ? Cursors.Cross
            : Cursors.Arrow;
    }

    /// <summary>滤镜种类循环按钮：点一次换下一个，ToolTip 显示当前种类中文名。</summary>
    private static readonly FilterKind[] FilterCycle =
    {
        FilterKind.Mosaic,
        FilterKind.GaussianBlur,
        FilterKind.Grayscale,
        FilterKind.Invert,
        FilterKind.Brightness,
        FilterKind.Emboss,
    };

    // ---------------- 箭头头型 / 线型循环（v0.4.1 Task 11） ----------------

    /// <summary>
    /// 头型循环顺序：**只放真实实现的 8 种**（占位头型不进 UI——
    /// 点一下换到"渲染时退化成箭头"的占位项，用户会以为按钮坏了）。
    ///
    /// 顺序按"外观差异"排，相邻两项一眼能看出区别：
    /// 箭头 → 三角 → 空心三角 → 横杠 → 圆点 → 圆 → 菱形 → 回到箭头。
    /// </summary>
    private static readonly ArrowheadKind[] ArrowheadCycle =
    {
        ArrowheadKind.Arrow,
        // None = 不要头 → 就是一条直线。这是计划里 `Line`（直线）工具的落地方式：
        // 不额外占一个工具位，而是箭头工具的一种"无头"状态（数学上严格等价于直线）。
        ArrowheadKind.None,
        ArrowheadKind.Triangle,
        ArrowheadKind.TriangleOutline,
        ArrowheadKind.Bar,
        ArrowheadKind.Dot,
        ArrowheadKind.Circle,
        ArrowheadKind.Diamond,
    };

    /// <summary>线型循环顺序。</summary>
    private static readonly StrokeStyle[] StrokeStyleCycle =
    {
        StrokeStyle.Solid,
        StrokeStyle.Dashed,
        StrokeStyle.Dotted,
    };

    /// <summary>当前箭头头型（供验证读取）。</summary>
    public ArrowheadKind CurrentArrowhead => _arrowhead;

    /// <summary>当前箭头线型（供验证读取）。</summary>
    public StrokeStyle CurrentStrokeStyle => _strokeStyle;

    /// <summary>头型的中文名（ToolTip 与报告都用它）。</summary>
    internal static string ArrowheadName(ArrowheadKind kind) => kind switch
    {
        ArrowheadKind.Arrow => "箭头",
        ArrowheadKind.None => "无头（直线）",
        ArrowheadKind.Triangle => "三角",
        ArrowheadKind.TriangleOutline => "空心三角",
        ArrowheadKind.Bar => "横杠",
        ArrowheadKind.Dot => "圆点",
        ArrowheadKind.Circle => "圆",
        ArrowheadKind.Diamond => "菱形",
        _ => "箭头",        // 占位头型退化成箭头，名字一致（不谎报"支持"）
    };

    /// <summary>线型的中文名。</summary>
    internal static string StrokeStyleName(StrokeStyle style) => style switch
    {
        StrokeStyle.Dashed => "虚线",
        StrokeStyle.Dotted => "点线",
        _ => "实线",        // Solid 与未知值都当实线
    };

    // v0.5.0：工具条改成矢量图标 + 二级菜单后，原来那两个「单字字形」方法
    // （ArrowheadGlyph / StrokeStyleGlyph）与循环点击处理器（OnCycleArrowhead /
    // OnCycleStrokeStyle）已经没有任何调用点，删掉以免误以为还在用。
    // 注意 NextArrowhead / NextStrokeStyle 要留着：它们的纯循环逻辑有单元测试覆盖，
    // 而且菜单外的键盘快捷操作将来可能还用得上。

    /// <summary>下一个头型（纯循环，末尾回到开头）。</summary>
    internal static ArrowheadKind NextArrowhead(ArrowheadKind current)
    {
        var idx = Array.IndexOf(ArrowheadCycle, current);
        // 当前值不在循环里（理论上不会）时从第一个开始，绝不返回越界下标。
        if (idx < 0) return ArrowheadCycle[0];
        return ArrowheadCycle[(idx + 1) % ArrowheadCycle.Length];
    }

    /// <summary>下一个线型（纯循环，末尾回到开头）。</summary>
    internal static StrokeStyle NextStrokeStyle(StrokeStyle current)
    {
        var idx = Array.IndexOf(StrokeStyleCycle, current);
        if (idx < 0) return StrokeStyleCycle[0];
        return StrokeStyleCycle[(idx + 1) % StrokeStyleCycle.Length];
    }

    private void SelectArrowhead(ArrowheadKind kind)
    {
        // 占位头型收归成 Arrow：按钮永远只显示真实支持的 8 种之一，不谎报能力。
        _arrowhead = ArrowheadGeometry.Normalize(kind);
        // v0.5.0 起按钮是纯图标（Content 由 XAML 里的 Path 提供），不再往 Content 塞字形，
        // 否则会把 Path 顶掉、按钮变成一个孤零零的字符。状态只体现在 ToolTip 与菜单勾选。
        BtnArrowhead.ToolTip = $"箭头头型：{ArrowheadName(_arrowhead)}（点击选择）";
        SyncArrowheadMenuChecks();
    }

    private void SelectStrokeStyle(StrokeStyle style)
    {
        _strokeStyle = style;
        BtnStrokeStyle.ToolTip = $"箭头线型：{StrokeStyleName(style)}（点击选择）";
        SyncStrokeStyleMenuChecks();
    }

    // ---------------- v0.5.0 箭头样式二级菜单 ----------------
    //
    // 原来头型/线型是"点一下换下一种"的循环按钮：14 种头型要连点十几次，
    // 点过头也没有往回的路。改成下拉菜单后，一次看到全部选项、当前项打勾、点哪是哪个。
    //
    // 三个菜单都在 XAML 里用 <Button.ContextMenu> 挂在按钮上，这里只负责填内容。
    // 每次打开前重建一遍，避免"上次打开后状态变了、勾还停在旧位置"。

    /// <summary>点箭头头型按钮：重建并弹出菜单。</summary>
    private void OnOpenArrowheadMenu(object sender, RoutedEventArgs e)
    {
        BuildArrowheadMenu();
        OpenMenuOf(BtnArrowhead);
    }

    /// <summary>点线型按钮：重建并弹出菜单。</summary>
    private void OnOpenStrokeStyleMenu(object sender, RoutedEventArgs e)
    {
        BuildStrokeStyleMenu();
        OpenMenuOf(BtnStrokeStyle);
    }

    /// <summary>点箭头形态按钮：重建并弹出菜单。</summary>
    private void OnOpenArrowTypeMenu(object sender, RoutedEventArgs e)
    {
        BuildArrowTypeMenu();
        OpenMenuOf(BtnArrowType);
    }

    /// <summary>把按钮上挂的 ContextMenu 弹到按钮左下角。</summary>
    private static void OpenMenuOf(Button button)
    {
        var menu = button.ContextMenu;
        if (menu is null) return;

        // PlacementTarget 必须显式设，否则菜单会跑到屏幕左上角。
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>重建头型菜单：每一项带中文名，当前项打勾。</summary>
    private void BuildArrowheadMenu()
    {
        var menu = ArrowheadMenu;
        menu.Items.Clear();

        foreach (var kind in ArrowheadCycle)
        {
            var item = new MenuItem
            {
                Header = ArrowheadName(kind),
                IsCheckable = true,
                IsChecked = ArrowheadGeometry.Normalize(kind) == _arrowhead,
            };
            var captured = kind;
            item.Click += (_, _) => SelectArrowhead(captured);
            menu.Items.Add(item);
        }
    }

    /// <summary>重建线型菜单。</summary>
    private void BuildStrokeStyleMenu()
    {
        var menu = StrokeStyleMenu;
        menu.Items.Clear();

        foreach (var style in StrokeStyleCycle)
        {
            var item = new MenuItem
            {
                Header = StrokeStyleName(style),
                IsCheckable = true,
                IsChecked = style == _strokeStyle,
            };
            var captured = style;
            item.Click += (_, _) => SelectStrokeStyle(captured);
            menu.Items.Add(item);
        }
    }

    /// <summary>
    /// 重建箭头形态菜单（直线 / 曲线 / 折线，v0.5.0 新增能力）。
    ///
    /// 形态与头型是**两个独立维度**：曲线箭头也可以带菱形头，折线箭头也可以无头。
    /// 所以单独一个按钮，不塞进头型菜单里。
    /// </summary>
    private void BuildArrowTypeMenu()
    {
        var menu = ArrowTypeMenu;
        menu.Items.Clear();

        foreach (var type in ArrowTypeCycle)
        {
            var item = new MenuItem
            {
                Header = ArrowTypeName(type),
                IsCheckable = true,
                IsChecked = type == _arrowType,
            };
            var captured = type;
            item.Click += (_, _) => SelectArrowType(captured);
            menu.Items.Add(item);
        }
    }

    /// <summary>同步头型菜单的勾选状态（不改菜单结构，只改 IsChecked）。</summary>
    private void SyncArrowheadMenuChecks()
    {
        if (ArrowheadMenu.Items.Count != ArrowheadCycle.Length) return;

        for (var i = 0; i < ArrowheadCycle.Length; i++)
        {
            if (ArrowheadMenu.Items[i] is MenuItem item)
            {
                item.IsChecked = ArrowheadGeometry.Normalize(ArrowheadCycle[i]) == _arrowhead;
            }
        }
    }

    /// <summary>同步线型菜单的勾选状态。</summary>
    private void SyncStrokeStyleMenuChecks()
    {
        if (StrokeStyleMenu.Items.Count != StrokeStyleCycle.Length) return;

        for (var i = 0; i < StrokeStyleCycle.Length; i++)
        {
            if (StrokeStyleMenu.Items[i] is MenuItem item)
            {
                item.IsChecked = StrokeStyleCycle[i] == _strokeStyle;
            }
        }
    }

    /// <summary>当前箭头形态（供验证读取）。</summary>
    public ArrowType CurrentArrowType => _arrowType;

    private void SelectArrowType(ArrowType type)
    {
        _arrowType = type;
        BtnArrowType.ToolTip = $"箭头形态：{ArrowTypeName(type)}（点击选择）";
    }

    /// <summary>箭头形态的中文名。</summary>
    internal static string ArrowTypeName(ArrowType type) => type switch
    {
        ArrowType.Straight => "直线",
        ArrowType.Curve => "曲线",
        ArrowType.Elbow => "折线",
        _ => "直线",
    };

    /// <summary>可选的箭头形态（顺序即菜单顺序）。</summary>
    private static readonly ArrowType[] ArrowTypeCycle =
    {
        ArrowType.Straight,
        ArrowType.Curve,
        ArrowType.Elbow,
    };


    /// <summary>当前选中的滤镜种类（供验证读取）。</summary>
    public FilterKind CurrentFilterKind => _filterKind;

    /// <summary>占位字形：单字提示当前滤镜种类，避免工具条变宽（文案细节见 ToolTip）。</summary>
    private static string GlyphOf(FilterKind kind) => kind switch
    {
        FilterKind.Mosaic => "马",
        FilterKind.GaussianBlur => "糊",
        FilterKind.Grayscale => "灰",
        FilterKind.Invert => "反",
        FilterKind.Brightness => "亮",
        FilterKind.Emboss => "浮",
        _ => "滤",
    };

    private void OnCycleFilterKind(object sender, RoutedEventArgs e) => SelectFilterKind(NextFilterKind(_filterKind));

    /// <summary>下一个滤镜种类（纯循环，末尾回到开头）。</summary>
    internal static FilterKind NextFilterKind(FilterKind current)
    {
        var idx = Array.IndexOf(FilterCycle, current);
        return FilterCycle[(idx + 1) % FilterCycle.Length];
    }

    private void SelectFilterKind(FilterKind kind)
    {
        _filterKind = kind;
        var name = ImageFilters.DisplayName(kind);
        BtnFilterKind.Content = GlyphOf(kind);
        BtnFilterKind.ToolTip = $"滤镜种类：{name}（点击切换）";

        // 画笔模式下高斯模糊会退化为马赛克，提示里说清楚，用户不会以为选错了。
        if (kind == FilterKind.GaussianBlur)
        {
            BtnFilterKind.ToolTip = $"滤镜种类：{name}（点击切换）\n画笔模式下退化为马赛克";
        }
    }

    private static void SetToolButton(Button b, bool active) =>
        b.Background = active
            ? new SolidColorBrush(Color.FromArgb(0x44, 0xFF, 0xFF, 0xFF))
            : Brushes.Transparent;

    // ---- v0.5.0 阶段四：选择工具 ----
    private void OnToolSelect(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Select);

    private void OnToolArrow(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Arrow);
    private void OnToolPen(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Pen);
    private void OnToolMosaic(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Mosaic);
    private void OnToolText(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Text);
    private void OnToolSerial(object sender, RoutedEventArgs e) => SelectTool(EditorTool.SerialNumber);

    // ---------------- v0.5.1 形状二级菜单 ----------------
    //
    // 原来「矩形」（ToolRect，走 RectAnnotation）与「矩形形状」（ToolShape，走
    // ShapeAnnotation）是两个按钮，画出来是同一种东西——这是 v0.4.1 移植时
    // 新旧两套实现并存留下的重复。连同椭圆 / 菱形 / 思考气泡一起收进一个菜单。
    //
    // 交互：点按钮弹出菜单，选中的形状直接成为当前工具。

    /// <summary>点形状按钮：重建菜单并弹出。</summary>
    private void OnOpenShapeMenu(object sender, RoutedEventArgs e)
    {
        BuildShapeMenu();
        OpenMenuOf(ToolShapeMenu);
    }

    /// <summary>重建形状菜单，当前工具在那项打勾。</summary>
    private void BuildShapeMenu()
    {
        var menu = ShapeMenu;
        menu.Items.Clear();

        // 矩形用 EditorTool.Shape（ShapeAnnotation）而不是老的 Rect：
        // 老实现只为历史兼容保留，新画的统一走 ShapeAnnotation，样式能力更全。
        AddShapeItem(menu, "矩形", EditorTool.Shape);
        AddShapeItem(menu, "椭圆", EditorTool.Ellipse);
        AddShapeItem(menu, "菱形", EditorTool.Diamond);
        AddShapeItem(menu, "思考气泡", EditorTool.Bubble);
    }

    private void AddShapeItem(ContextMenu menu, string name, EditorTool tool)
    {
        var item = new MenuItem
        {
            Header = name,
            IsCheckable = true,
            // Rect 与 Shape 视为同一项（都画矩形）
            IsChecked = _tool == tool || (tool == EditorTool.Shape && _tool == EditorTool.Rect),
        };
        var captured = tool;
        item.Click += (_, _) => SelectTool(captured);
        menu.Items.Add(item);
    }

    // ---------------- v0.5.0 气泡样式二级菜单 ----------------
    //
    // 原来「思考气泡」和「对话气泡」各占一个工具位，但它们本质是同一个
    // "球体 + 尾巴"的两种画法。合并成一个按钮 + 下拉菜单：
    // 点开选样式，选中的那个直接成为当前工具。

    /// <summary>点气泡按钮：重建菜单并弹出。</summary>
    private void OnOpenBubbleMenu(object sender, RoutedEventArgs e)
    {
        BuildBubbleMenu();
        OpenMenuOf(ToolBubbleMenu);
    }

    /// <summary>重建气泡样式菜单。</summary>
    private void BuildBubbleMenu()
    {
        var menu = BubbleMenu;
        menu.Items.Clear();

        // 当前选中的气泡样式（用来打勾）。默认是思考气泡。
        var current = _tool is EditorTool.Bubble or EditorTool.ChatBubble ? _tool : EditorTool.Bubble;

        AddBubbleItem(menu, "思考气泡", EditorTool.Bubble, current);
        AddBubbleItem(menu, "对话气泡", EditorTool.ChatBubble, current);
    }

    private void AddBubbleItem(ContextMenu menu, string name, EditorTool tool, EditorTool current)
    {
        var item = new MenuItem
        {
            Header = name,
            IsCheckable = true,
            IsChecked = tool == current,
        };
        var captured = tool;
        item.Click += (_, _) => SelectTool(captured);
        menu.Items.Add(item);
    }
    private void OnToolHighlight(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Highlight);
    private void OnToolSpotlight(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Spotlight);
    private void OnToolRectEraser(object sender, RoutedEventArgs e) => SelectTool(EditorTool.RectEraser);
    private void OnToolPenEraser(object sender, RoutedEventArgs e) => SelectTool(EditorTool.PenEraser);
    private void OnToolRectFilter(object sender, RoutedEventArgs e) => SelectTool(EditorTool.RectFilter);
    private void OnToolPenFilter(object sender, RoutedEventArgs e) => SelectTool(EditorTool.PenFilter);
    private void OnToolChatBubble(object sender, RoutedEventArgs e) => SelectTool(EditorTool.ChatBubble);
    private void OnToolBracket(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Bracket);
    private void OnToolDistance(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Distance);
    private void OnToolAngle(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Angle);

    // ---- v0.4.1 放大镜族（Task 10）----
    private void OnToolMagnifier(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Magnifier);
    private void OnToolWatermark(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Watermark);
    private void OnToolPenHighlight(object sender, RoutedEventArgs e) => SelectTool(EditorTool.PenHighlight);

    // ---------------- 测距单位循环（v0.4.1 Task 9） ----------------

    /// <summary>当前测距单位（供验证读取）。</summary>
    public DistanceUnit CurrentDistanceUnit => _distanceUnit;

    private void OnCycleDistanceUnit(object sender, RoutedEventArgs e) =>
        SelectDistanceUnit(Measurement.NextUiDistanceUnit(_distanceUnit));

    /// <summary>夹取到 UI 的 4 种单位并更新按钮提示（越界时退回 px）。</summary>
    internal void SelectDistanceUnit(DistanceUnit unit)
    {
        // 只允许 UI 循环里的 4 种：按钮永远显示当前单位，不显示 m/km/pt/ft。
        if (!Measurement.UiDistanceUnits.Contains(unit)) unit = Measurement.UiDistanceUnits[0];

        _distanceUnit = unit;
        var label = Measurement.UnitLabel(unit);
        BtnUnit.Content = label;
        BtnUnit.ToolTip = $"测距单位：{label}（点击切换 px / cm / mm / in）";
    }

    // ---------------- 字号调节（v0.4.1 Task 8） ----------------

    /// <summary>当前文字字号（供验证读取）。</summary>
    public int CurrentFontSize => (int)_fontSize;

    private void OnFontUp(object sender, RoutedEventArgs e) => SetFontSize(_fontSize + FontSizeStep);
    private void OnFontDown(object sender, RoutedEventArgs e) => SetFontSize(_fontSize - FontSizeStep);

    /// <summary>
    /// 夹到 12~48 并更新按钮提示。越界时**保持原值**而不是贴边——
    /// 贴边会让用户以为还能继续点，实际什么都没变，提示里直接报当前值更诚实。
    /// </summary>
    internal void SetFontSize(double size)
    {
        _fontSize = Math.Clamp(size, TextAnnotation.MinFontSize, TextAnnotation.MaxFontSize);
        BtnFontUp.IsEnabled = _fontSize < TextAnnotation.MaxFontSize;
        BtnFontDown.IsEnabled = _fontSize > TextAnnotation.MinFontSize;
        BtnFontUp.ToolTip = $"字号增大（当前 {CurrentFontSize}）";
        BtnFontDown.ToolTip = $"字号减小（当前 {CurrentFontSize}）";
    }

    // ---------------- 颜色选择 ----------------

    private void OnPickColorRed(object sender, MouseButtonEventArgs e) => SetColor(Color.FromRgb(0xED, 0x4B, 0x4B));
    private void OnPickColorOrange(object sender, MouseButtonEventArgs e) => SetColor(Color.FromRgb(0xF5, 0xA6, 0x23));
    private void OnPickColorYellow(object sender, MouseButtonEventArgs e) => SetColor(Color.FromRgb(0xF7, 0xD0, 0x46));
    private void OnPickColorGreen(object sender, MouseButtonEventArgs e) => SetColor(Color.FromRgb(0x45, 0xC4, 0x6A));
    private void OnPickColorBlue(object sender, MouseButtonEventArgs e) => SetColor(Color.FromRgb(0x3E, 0x9B, 0xF0));
    private void OnPickColorWhite(object sender, MouseButtonEventArgs e) => SetColor(Color.FromRgb(0xF0, 0xF0, 0xF0));
    private void OnPickColorBlack(object sender, MouseButtonEventArgs e) => SetColor(Color.FromRgb(0x1A, 0x1A, 0x1A));

    private void SetColor(Color c)
    {
        _color = c;
        UpdateColorSelection();
    }

    /// <summary>选中的色块加一圈白边高亮，其余淡边。</summary>
    private void UpdateColorSelection()
    {
        var swatches = new (Border Box, Color Color)[]
        {
            (ColorRed, Color.FromRgb(0xED, 0x4B, 0x4B)),
            (ColorOrange, Color.FromRgb(0xF5, 0xA6, 0x23)),
            (ColorYellow, Color.FromRgb(0xF7, 0xD0, 0x46)),
            (ColorGreen, Color.FromRgb(0x45, 0xC4, 0x6A)),
            (ColorBlue, Color.FromRgb(0x3E, 0x9B, 0xF0)),
            (ColorWhite, Color.FromRgb(0xF0, 0xF0, 0xF0)),
            (ColorBlack, Color.FromRgb(0x1A, 0x1A, 0x1A)),
        };

        foreach (var (box, color) in swatches)
        {
            var selected = color == _color;
            box.BorderThickness = new Thickness(selected ? 2 : 1);
            box.BorderBrush = new SolidColorBrush(selected
                ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
            box.Width = box.Height = selected ? 22 : 20;
        }
    }

    // ---------------- 坐标换算 ----------------

    /// <summary>
    /// 画布坐标 → 原图像素坐标。
    /// 全屏时 Image 用 Uniform 居中显示，要先算图片实际的显示矩形（可能带黑边）。
    /// </summary>
    private Point ToSourcePixel(Point canvasPoint)
    {
        var (imgRect, _) = ImageDisplayRect();
        if (imgRect.Width <= 0 || imgRect.Height <= 0) return canvasPoint;

        var sx = _source.PixelWidth / imgRect.Width;
        var sy = _source.PixelHeight / imgRect.Height;
        return new Point((canvasPoint.X - imgRect.X) * sx, (canvasPoint.Y - imgRect.Y) * sy);
    }

    /// <summary>反方向：原图像素 → 画布坐标。</summary>
    private Point ToCanvasPoint(double px, double py)
    {
        var (imgRect, _) = ImageDisplayRect();
        var (sx, sy) = ScaleFactors();
        return new Point(imgRect.X + px * sx, imgRect.Y + py * sy);
    }

    private (double sx, double sy) ScaleFactors()
    {
        var (imgRect, _) = ImageDisplayRect();
        // 图像没显示出来（未布局、尺寸为 0 或 NaN）时不能拿它做除数，否则整条链路都是 NaN。
        if (!(imgRect.Width > 0) || !(imgRect.Height > 0)) return (1, 1);
        return (_source.PixelWidth / imgRect.Width, _source.PixelHeight / imgRect.Height);
    }

    /// <summary>Image 在 Uniform 拉伸下的实际显示矩形（画布坐标），以及缩放比。</summary>
    private (Rect Rect, double Scale) ImageDisplayRect()
    {
        var hostW = CanvasHost.ActualWidth > 0 ? CanvasHost.ActualWidth : CanvasHost.Width;
        var hostH = CanvasHost.ActualHeight > 0 ? CanvasHost.ActualHeight : CanvasHost.Height;
        // 注意：这两行必须各自成句。原写法 `if (a || b) x = Width; y = Height;` 缺大括号，
        // 导致 hostH 被无条件覆盖成 Height（窗口未 Show 时是 NaN），一路把缩放算成 NaN。
        if (hostW <= 0) hostW = Width;
        if (hostH <= 0) hostH = Height;
        // 未 Show 时 Width/Height 可能是 NaN，兜底成 0，否则下面算 Scale 会一路 NaN。
        if (double.IsNaN(hostW)) hostW = 0;
        if (double.IsNaN(hostH)) hostH = 0;

        var pw = _source.PixelWidth;
        var ph = _source.PixelHeight;
        if (pw <= 0 || ph <= 0) return (new Rect(0, 0, 0, 0), 1);

        var scale = Math.Min(hostW / pw, hostH / ph);
        var w = pw * scale;
        var h = ph * scale;
        var x = (hostW - w) / 2;
        var y = (hostH - h) / 2;
        return (new Rect(x, y, w, h), scale);
    }

    // ================= v0.5.0 阶段四：选择工具（Select） =================
    //
    // 分工：命中测试 / 手柄位置 / 多选包围盒 / 吸附全部走 Hangline.Core 的纯函数
    // （SelectionGeometry、Snapping，已由 634 个测试覆盖）；本类只负责
    //   ① 把鼠标画布坐标换成原图像素坐标，
    //   ② 维护「选中了谁」与「拖动中的临时位移」，
    //   ③ 在 InkLayer 上画选中框、8 个手柄、吸附参考线。
    //
    // 关键约束：拖动过程中**绝不**改 _annotations（那会让撤销栈里多出几十步），
    // 只在松手时一次 Replace 提交。

    /// <summary>当前选中的标注下标；-1 = 没选中（供验证读取）。</summary>
    public int SelectedIndex => _selectedIndex;

    /// <summary>当前选中的标注数量（0 或 1，多选批量编辑留 TODO）。</summary>
    public int SelectedCount => _selectedIndices.Count;

    /// <summary>
    /// 按下：命中手柄 → 记下手柄（本阶段按平移处理）；命中标注 → 选中；
    /// 命中空白 → 清空选择并开始框选。
    /// </summary>
    private void HandleSelectDown(Point canvasPoint)
    {
        var img = ToSourcePixel(canvasPoint);
        var pt = new Vec2(img.X, img.Y);

        _dragStart = canvasPoint;      // OnInkUp 的既有管线要用（矩形预览的起点）
        _dragging = true;
        _dragStartImage = pt;
        _dragDelta = new Vec2(0, 0);
        _snapGuides = Array.Empty<SnapGuide>();
        _marqueeStart = null;
        _activeHandle = null;

        var snapshot = _annotations.Snapshot();

        // ① 先试手柄：手柄压在标注的角上，必须先判它，否则永远抓不到角。
        //    平台：本阶段只做**平移**，抓到哪个手柄都按平移处理（见 HandleSelectMove 的 TODO）。
        //    光标按手柄方向换一下，用户能看出"抓到的是角/边"，
        //    即使实际行为还是平移——不如 v0.5.1 之后才会真的缩放。
        if (TryHitHandleOfSelection(pt, snapshot))
        {
            if (_activeHandle is { } h) InkLayer.Cursor = HandleCursor(h);
            RedrawInk(null, null);
            return;
        }

        // ② 再试标注本体：**倒序**遍历——后画的在上，命中最上面那个。
        var hitIndex = -1;
        for (var i = snapshot.Count - 1; i >= 0; i--)
        {
            if (SelectionGeometry.Contains(ToBox(snapshot[i].Bounds), pt))
            {
                hitIndex = i;
                break;
            }
        }

        if (hitIndex >= 0)
        {
            // Shift 点击 = 加选 / 减选（多选容器维护好了，批量编辑留 TODO）。
            var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (shift && _selectedIndices.Contains(hitIndex))
            {
                _selectedIndices.Remove(hitIndex);
                _selectedIndex = _selectedIndices.Count > 0
                    ? _selectedIndices.Min()      // 退化为集合里最小的那个，保持单选语义
                    : -1;
            }
            else
            {
                SelectOnly(hitIndex);
            }

            RedrawInk(null, null);
            return;
        }

        // ③ 空白处：清空选择 + 开始框选。
        //    Shift 按住时**不清**，框到的结果追加进已有选择（与 Shift 点选加选的语义一致）。
        var additive = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (!additive)
        {
            ClearSelection();
        }

        _marqueeStart = pt;
        _marqueeEnd = pt;
        _marqueeAdditive = additive;
        InkLayer.Cursor = Cursors.Cross;      // 框选中用十字，与"拖出一块区域"的语义一致
        RedrawInk(null, null);
    }

    /// <summary>
    /// 拖动中：框选更新矩形；有选中项则算平移 + 吸附，只做**预览**。
    /// </summary>
    private void HandleSelectMove(Point canvasPoint)
    {
        var img = ToSourcePixel(canvasPoint);
        var pt = new Vec2(img.X, img.Y);

        // 框选状态：只更新矩形，松手才算选中了哪些。
        if (_marqueeStart is not null)
        {
            _marqueeEnd = pt;
            RedrawInk(null, null);
            return;
        }

        if (_selectedIndices.Count == 0)
        {
            RedrawInk(null, null);
            return;
        }

        var snapshot = _annotations.Snapshot();
        if (snapshot.Count == 0) return;

        // 原始位移（相对按下点）。
        _dragDelta = new Vec2(pt.X - _dragStartImage.X, pt.Y - _dragStartImage.Y);

        // 吸附修正：拿「已应用位移的包围盒」去和其它标注算，把修正量并进位移。
        // 多选时用 Union 包围盒当拖动框（选区整体吸附，不是每项各自吸）。
        //
        // TODO(v0.5.1 缩放)：_activeHandle 非 null 时这里应按手柄方向改 Bounds 的对应边。
        //   Annotation 目前没有通用的 Resize 方法（每个子类的几何字段都不一样），
        //   需要先给它加 Resize(SelectionHandle, dx, dy) 才能在 UI 层落地。
        //   在此之前手柄拖动**按平移处理**，视觉上仍是"整体挪走"而不是"拉大"。
        var targets = DragTargets(snapshot.Count);
        var selected = new List<Box>(targets.Count);
        foreach (var i in targets) selected.Add(ToBox(snapshot[i].Bounds));

        var union = SelectionGeometry.Union(selected);
        if (union is not null)
        {
            var moved = OffsetBox(union.Value, _dragDelta);

            var others = new List<Box>(snapshot.Count - targets.Count);
            for (var i = 0; i < snapshot.Count; i++)
            {
                if (_selectedIndices.Contains(i)) continue;
                others.Add(ToBox(snapshot[i].Bounds));
            }

            var snap = Snapping.Compute(
                moved, others, _source.PixelWidth, _source.PixelHeight, _snapConfig);

            _dragDelta = new Vec2(_dragDelta.X + snap.Dx, _dragDelta.Y + snap.Dy);
            _snapGuides = _snapConfig.ShowGuides ? snap.Guides : Array.Empty<SnapGuide>();
        }

        RedrawInk(null, null);
    }

    /// <summary>
    /// 松手：框选结算 → 选中框内全部标注；平移结算 → 一次 Replace 提交。
    /// </summary>
    private void HandleSelectUp(Vec2 endImage)
    {
        var wasMarquee = _marqueeStart is not null;
        _activeHandle = null;
        _snapGuides = Array.Empty<SnapGuide>();

        if (wasMarquee)
        {
            var start = _marqueeStart!.Value;
            _marqueeStart = null;
            InkLayer.Cursor = Cursors.Arrow;      // 框选结束，光标回到普通箭头
            SelectInMarquee(start, endImage);
            return;
        }

        // 位移小到看不出来就当"点了一下"：不提交，免得多一步无意义的撤销。
        // 0.5 原图像素 ≈ 屏幕上半像素，肉眼不可见。
        if (_selectedIndices.Count == 0) return;
        if (Math.Abs(_dragDelta.X) < 0.5 && Math.Abs(_dragDelta.Y) < 0.5) return;

        // 手柄拖动本阶段也走平移（缩放留 v0.5.1 的 TODO，见 HandleSelectMove）。
        CommitTranslate(_dragDelta);
    }

    /// <summary>
    /// 提交一次平移：<c>Translate</c> 出新实例 + <see cref="UndoStack{T}.Replace"/>，
    /// 于是整次拖动在撤销栈里只是**一步**。
    ///
    /// 多选时对集合里每一项各 Replace 一次；<c>Replace</c> 不改变长度，
    /// 所以下标在循环中始终有效（倒序也不需要，这里保持正序更易读）。
    ///
    /// ⚠ 已知限制（单选场景不受影响）：多选拖动是 N 次 Replace，撤销要按 N 次才能全退回。
    /// 真正的"多选一步撤销"需要给 UndoStack 加批量事务语义——那要改 Core，
    /// 而 Core 已冻结（634 个测试通过），所以留到能做 Core 变更时再处理。
    /// TODO(v0.5.1)：多选拖动合并成一步撤销。
    /// </summary>
    private void CommitTranslate(Vec2 delta)
    {
        var snapshot = _annotations.Snapshot();
        var targets = DragTargets(snapshot.Count);
        if (targets.Count == 0) return;

        var changed = false;
        foreach (var i in targets)
        {
            if (i < 0 || i >= snapshot.Count) continue;

            var moved = snapshot[i].Translate(delta.X, delta.Y);
            if (ReferenceEquals(moved, snapshot[i])) continue;   // 不支持移动的标注

            if (_annotations.Replace(i, moved)) changed = true;
        }

        if (changed) UpdateUndoButtons();
    }

    /// <summary>
    /// 本次拖动的目标下标：多选集合非空就用它，否则退化成单选的那一个。
    /// 两个容器在正常情况下是一致的，退化分支只是为了容错。
    /// </summary>
    private List<int> DragTargets(int count)
    {
        if (_selectedIndices.Count > 0)
        {
            return _selectedIndices.Where(i => i >= 0 && i < count).ToList();
        }

        if (_selectedIndex >= 0 && _selectedIndex < count)
        {
            return new List<int> { _selectedIndex };
        }

        return new List<int>();
    }

    /// <summary>选中唯一一项（同时把多选集合重置成它）。</summary>
    private void SelectOnly(int index)
    {
        _selectedIndices.Clear();
        if (index >= 0 && index < _annotations.Count)
        {
            _selectedIndices.Add(index);
            _selectedIndex = index;
        }
        else
        {
            _selectedIndex = -1;
        }
    }

    /// <summary>清空选择状态（不动标注本身）。</summary>
    private void ClearSelection()
    {
        _selectedIndex = -1;
        _selectedIndices.Clear();
        _activeHandle = null;
        _marqueeStart = null;
        _snapGuides = Array.Empty<SnapGuide>();

        // 光标可能停在某个缩放手柄的形状上（SizeNWSE 之类），清掉选择就恢复普通箭头，
        // 否则明明什么都没选中，光标还在暗示"可以拉"。
        if (_tool == EditorTool.Select) InkLayer.Cursor = Cursors.Arrow;
    }

    /// <summary>全选（Ctrl+A）：单选语义下取最后一项，同时把集合填满。</summary>
    private void SelectAll()
    {
        var count = _annotations.Count;
        _selectedIndices.Clear();
        for (var i = 0; i < count; i++) _selectedIndices.Add(i);
        _selectedIndex = count > 0 ? count - 1 : -1;
    }

    /// <summary>
    /// 框选结算：把**完全落在**框内的标注选进来（部分相交不算，避免误选）。
    ///
    /// <see cref="_marqueeAdditive"/> 为 true 时（Shift 拖框）是追加，不清已有选择——
    /// 与 Shift 点选加选保持同一套心智模型。
    /// </summary>
    private void SelectInMarquee(Vec2 a, Vec2 b)
    {
        var x = Math.Min(a.X, b.X);
        var y = Math.Min(a.Y, b.Y);
        var w = Math.Abs(b.X - a.X);
        var h = Math.Abs(b.Y - a.Y);

        // 太小的一抖手不当框选用（否则每次空白处单击都会"框"到落点附近的标注）。
        if (w < 3 || h < 3) return;

        var box = new Box(x, y, w, h);
        var snapshot = _annotations.Snapshot();

        if (!_marqueeAdditive) _selectedIndices.Clear();
        for (var i = 0; i < snapshot.Count; i++)
        {
            var r = snapshot[i].Bounds;
            if (SelectionGeometry.Contains(box, new Vec2(r.Left, r.Top))
                && SelectionGeometry.Contains(box, new Vec2(r.Right, r.Bottom)))
            {
                _selectedIndices.Add(i);
            }
        }
        _marqueeAdditive = false;

        _selectedIndex = _selectedIndices.Count > 0 ? _selectedIndices.Min() : -1;
    }

    /// <summary>
    /// 试命中当前选中框的 8 个手柄。命中就记下 <see cref="_activeHandle"/> 并返回 true。
    ///
    /// 平台说明：本阶段抓到手柄也只做平移（见 <see cref="HandleSelectMove"/> 的 TODO）。
    /// </summary>
    private bool TryHitHandleOfSelection(Vec2 point, IReadOnlyList<Annotation> snapshot)
    {
        if (_selectedIndex < 0 || _selectedIndex >= snapshot.Count) return false;

        var box = SelectionBoxOf(snapshot);
        if (box is null) return false;

        foreach (SelectionHandle h in Enum.GetValues<SelectionHandle>())
        {
            if (SelectionGeometry.HitHandle(box.Value, point, h))
            {
                _activeHandle = h;
                return true;
            }
        }

        return false;
    }

    /// <summary>手柄对应的缩放光标（对角/上下/左右）。</summary>
    private static Cursor HandleCursor(SelectionHandle h) => h switch
    {
        SelectionHandle.TopLeft or SelectionHandle.BottomRight => Cursors.SizeNWSE,
        SelectionHandle.TopRight or SelectionHandle.BottomLeft => Cursors.SizeNESW,
        SelectionHandle.Top or SelectionHandle.Bottom => Cursors.SizeNS,
        SelectionHandle.Left or SelectionHandle.Right => Cursors.SizeWE,
        _ => Cursors.Arrow,
    };

    /// <summary>
    /// 当前选中的包围盒（原图像素）：单选取它自己，多选取 <see cref="SelectionGeometry.Union"/>。
    /// 没选中返回 null。
    /// </summary>
    private Box? SelectionBoxOf(IReadOnlyList<Annotation> snapshot)
    {
        if (_selectedIndices.Count > 0)
        {
            var boxes = new List<Box>(_selectedIndices.Count);
            foreach (var i in _selectedIndices)
            {
                if (i >= 0 && i < snapshot.Count) boxes.Add(ToBox(snapshot[i].Bounds));
            }
            return SelectionGeometry.Union(boxes);
        }

        if (_selectedIndex >= 0 && _selectedIndex < snapshot.Count)
        {
            return ToBox(snapshot[_selectedIndex].Bounds);
        }

        return null;
    }

    /// <summary>WPF 的 <see cref="Rect"/> → Core 的 <see cref="Box"/>（Width/Height 为负时先归一）。</summary>
    private static Box ToBox(Rect r) =>
        new(Math.Min(r.Left, r.Right), Math.Min(r.Top, r.Bottom),
            Math.Abs(r.Width), Math.Abs(r.Height));

    /// <summary>Core 的 <see cref="Box"/> → WPF 的 <see cref="Rect"/>。</summary>
    private static Rect ToRect(Box b) => new(b.X, b.Y, b.Width, b.Height);

    /// <summary>把一个盒子整体平移。</summary>
    private static Box OffsetBox(Box b, Vec2 d) => new(b.X + d.X, b.Y + d.Y, b.Width, b.Height);

    /// <summary>
    /// 画选中框 + 8 个手柄 + 框选矩形 + 吸附参考线（v0.5.0 阶段四）。
    ///
    /// 由 <see cref="RedrawInk"/> 在**所有标注之后**调用，所以选中框永远压在最上层。
    /// 全部元素设 <c>IsHitTestVisible = false</c>：命中判定自己算，不让 WPF 抢走鼠标事件。
    /// </summary>
    private void DrawSelectionAdorners()
    {
        var snapshot = _annotations.Snapshot();

        // ① 吸附参考线：贯穿整个画布（垂直/水平各一条），只在拖动中且真吸上时出现。
        //    颜色/宽度取 SnapConfig 的默认值（#FF6B6B、1.0），与 Core 的源码对齐值一致。
        if (_snapGuides.Count > 0)
        {
            // 画布范围用 InkLayer 的实际布局尺寸（它是全屏铺开的），
            // 不用图片的显示矩形——任务要求参考线「贯穿整个画布」，
            // 图片四周的黑边同样要能看到线，否则吸附到画布边界时线会"短掉"。
            var layerW = InkLayer.ActualWidth > 0 ? InkLayer.ActualWidth : Width;
            var layerH = InkLayer.ActualHeight > 0 ? InkLayer.ActualHeight : Height;
            if (double.IsNaN(layerW)) layerW = 0;
            if (double.IsNaN(layerH)) layerH = 0;

            var c = _snapConfig.LineColor;
            var brush = new SolidColorBrush(Color.FromArgb(
                c.A == 0 ? (byte)0xFF : c.A, c.R, c.G, c.B));

            foreach (var g in _snapGuides)
            {
                Shape line;
                if (g.Axis == SnapAxis.Vertical)
                {
                    var x = ToCanvasPoint(g.Position, 0).X;
                    line = new Line { X1 = x, Y1 = 0, X2 = x, Y2 = layerH };
                }
                else
                {
                    var y = ToCanvasPoint(0, g.Position).Y;
                    line = new Line { X1 = 0, Y1 = y, X2 = layerW, Y2 = y };
                }

                line.Stroke = brush;
                line.StrokeThickness = _snapConfig.LineWidth;
                line.IsHitTestVisible = false;
                InkLayer.Children.Add(line);
            }
        }

        // ② 选中框：虚线矩形（多选时是 Union 包围盒）。
        var box = SelectionBoxOf(snapshot);
        if (box is not null)
        {
            var (_, scale) = ImageDisplayRect();
            var stroke = new SolidColorBrush(SelectionStrokeColor);

            var dash = new Rectangle
            {
                Width = Math.Max(1, box.Value.Width * scale),
                Height = Math.Max(1, box.Value.Height * scale),
                Stroke = stroke,
                StrokeThickness = 1.0,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Fill = Brushes.Transparent,
                IsHitTestVisible = false,
            };
            var tl = ToCanvasPoint(box.Value.X, box.Value.Y);
            Canvas.SetLeft(dash, tl.X);
            Canvas.SetTop(dash, tl.Y);
            InkLayer.Children.Add(dash);

            // ③ 8 个手柄：按 HandleCentre 定位，边长 HandleSize × 缩放（屏幕上看起来大小恒定
            //    于图像坐标口径，跟标注一起等比缩放——与 Snow Shot 一致）。
            var side = SelectionGeometry.HandleSize * scale;
            var handleStroke = new SolidColorBrush(HandleStrokeColor);

            foreach (SelectionHandle h in Enum.GetValues<SelectionHandle>())
            {
                var centre = SelectionGeometry.HandleCentre(box.Value, h);
                var c = ToCanvasPoint(centre.X, centre.Y);

                var dot = new Rectangle
                {
                    Width = side,
                    Height = side,
                    Fill = Brushes.White,
                    Stroke = handleStroke,
                    StrokeThickness = 1.0,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(dot, c.X - side / 2);
                Canvas.SetTop(dot, c.Y - side / 2);
                InkLayer.Children.Add(dot);
            }
        }

        // ④ 框选矩形（拖动中才有）：虚线，与选中框同色系的浅一点。
        if (_marqueeStart is not null)
        {
            var a = ToCanvasPoint(_marqueeStart.Value.X, _marqueeStart.Value.Y);
            var b = ToCanvasPoint(_marqueeEnd.X, _marqueeEnd.Y);
            var r = RectFrom(a, b);

            var marquee = new Rectangle
            {
                Width = r.Width,
                Height = r.Height,
                Stroke = new SolidColorBrush(SelectionStrokeColor),
                StrokeThickness = 1.0,
                StrokeDashArray = new DoubleCollection { 3, 3 },
                Fill = new SolidColorBrush(Color.FromArgb(0x1A, 0x3E, 0x9B, 0xF0)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(marquee, r.X);
            Canvas.SetTop(marquee, r.Y);
            InkLayer.Children.Add(marquee);
        }
    }

    // ---------------- 绘制交互 ----------------

    private void OnInkDown(object sender, MouseButtonEventArgs e)
    {
        if (_tool == EditorTool.None) return;

        var p = e.GetPosition(InkLayer);

        // v0.5.0 阶段四：选择工具**先于**所有绘制分支拦下，它不产生任何新标注。
        if (_tool == EditorTool.Select)
        {
            HandleSelectDown(p);
            InkLayer.CaptureMouse();
            e.Handled = true;
            return;
        }

        if (_tool == EditorTool.Text)
        {
            PromptText(p);
            e.Handled = true;
            return;
        }

        // 序号是「单击即放置」，不进拖动分支，也没有拖动预览。
        if (_tool == EditorTool.SerialNumber)
        {
            PlaceSerialNumber(p);
            e.Handled = true;
            return;
        }

        // 水印同样是「单击即放置」：铺满整图，位置没有意义，所以不拖。
        if (_tool == EditorTool.Watermark)
        {
            PlaceWatermark();
            e.Handled = true;
            return;
        }

        _dragStart = p;
        _dragging = true;

        if (_tool == EditorTool.Pen)
        {
            var sp = ToSourcePixel(p);
            _penPoints = new List<Vec2> { new(sp.X, sp.Y) };
        }
        else if (_tool == EditorTool.Mosaic)
        {
            var sp = ToSourcePixel(p);
            _mosaicPoints = new List<Vec2> { new(sp.X, sp.Y) };
        }
        else if (_tool == EditorTool.PenEraser)
        {
            var sp = ToSourcePixel(p);
            _penEraserPoints = new List<Vec2> { new(sp.X, sp.Y) };
        }
        else if (_tool == EditorTool.PenFilter)
        {
            var sp = ToSourcePixel(p);
            _penFilterPoints = new List<Vec2> { new(sp.X, sp.Y) };
        }
        else if (_tool == EditorTool.PenHighlight)
        {
            var sp = ToSourcePixel(p);
            _penHighlightPoints = new List<Vec2> { new(sp.X, sp.Y) };
        }

        InkLayer.CaptureMouse();
        e.Handled = true;
    }

    private void OnInkMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var p = e.GetPosition(InkLayer);

        // v0.5.0 阶段四：选择工具的拖动（平移预览 / 框选矩形）。
        if (_tool == EditorTool.Select)
        {
            HandleSelectMove(p);
            return;
        }

        if (_tool == EditorTool.Pen && _penPoints is not null)
        {
            var sp = ToSourcePixel(p);
            _penPoints.Add(new Vec2(sp.X, sp.Y));
            RedrawInk(_penPoints, null);
            return;
        }

        if (_tool == EditorTool.Mosaic && _mosaicPoints is not null)
        {
            var sp = ToSourcePixel(p);
            _mosaicPoints.Add(new Vec2(sp.X, sp.Y));
            RedrawInk(null, null, _mosaicPoints);
            return;
        }

        if (_tool == EditorTool.PenEraser && _penEraserPoints is not null)
        {
            var sp = ToSourcePixel(p);
            _penEraserPoints.Add(new Vec2(sp.X, sp.Y));
            RedrawInk(null, null, null, _penEraserPoints);
            return;
        }

        if (_tool == EditorTool.PenFilter && _penFilterPoints is not null)
        {
            var sp = ToSourcePixel(p);
            _penFilterPoints.Add(new Vec2(sp.X, sp.Y));
            RedrawInk(null, null, null, null, _penFilterPoints);
            return;
        }

        if (_tool == EditorTool.PenHighlight && _penHighlightPoints is not null)
        {
            var sp = ToSourcePixel(p);
            _penHighlightPoints.Add(new Vec2(sp.X, sp.Y));
            RedrawInk(null, null, null, null, null, _penHighlightPoints);
            return;
        }

        RedrawInk(null, p);
    }

    private void OnInkUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (InkLayer.IsMouseCaptured) InkLayer.ReleaseMouseCapture();

        var end = e.GetPosition(InkLayer);
        var startPx = ToSourcePixel(_dragStart);
        var endPx = ToSourcePixel(end);

        // v0.5.0 阶段四：选择工具松手——提交平移（一次 Replace = 一步撤销）/ 结算框选。
        if (_tool == EditorTool.Select)
        {
            HandleSelectUp(new Vec2(endPx.X, endPx.Y));
            RedrawInk(null, null);
            return;
        }

        switch (_tool)
        {
            case EditorTool.Rect:
                PushIfMeaningful(new RectAnnotation(RectFrom(startPx, endPx), _color));
                break;

            // 箭头：头型/线型取工具条的当前值（v0.4.1 Task 11）。
            // 已提交的箭头各自记住当时的头型/线型，改按钮不影响历史箭头。
            case EditorTool.Arrow:
                PushIfMeaningful(new ArrowAnnotation(
                    startPx, endPx, _color, _arrowhead, _strokeStyle));
                break;

            case EditorTool.Pen:
                if (_penPoints is { Count: > 1 })
                {
                    PushIfMeaningful(new StrokeAnnotation(_penPoints.ToList(), _color));
                }
                _penPoints = null;
                break;

            case EditorTool.Mosaic:
                if (_mosaicPoints is { Count: > 0 })
                {
                    // v0.5.1：把源图快照一起传进去，预览才能画真实马赛克
                    // （以前只传轨迹，预览只能画灰块占位）。
                    _annotations.Push(new MosaicAnnotation(
                        _mosaicPoints.ToList(), MosaicRadius, MosaicBlock, EnsureFrame()));
                    UpdateUndoButtons();
                }
                _mosaicPoints = null;
                break;

            // ---- v0.4.1 形状族（Task 4）----
            case EditorTool.Shape:
                PushIfMeaningful(new ShapeAnnotation(RectFrom(startPx, endPx), ShapeKind.Rectangle, _color));
                break;

            case EditorTool.Ellipse:
                PushIfMeaningful(new ShapeAnnotation(RectFrom(startPx, endPx), ShapeKind.Ellipse, _color));
                break;

            case EditorTool.Diamond:
                PushIfMeaningful(new ShapeAnnotation(RectFrom(startPx, endPx), ShapeKind.Diamond, _color));
                break;

            case EditorTool.Bubble:
                PushIfMeaningful(new ShapeAnnotation(RectFrom(startPx, endPx), ShapeKind.ThoughtBubble, _color));
                break;

            // ---- v0.4.1 高亮族（Task 5）----
            // 注意：高亮是"整图压暗 + 选区挖洞"，所以它的 Bounds 只记洞；
            // 拖一个很小的框等于给整张图压暗、只留一个小亮点，必须丢弃。
            case EditorTool.Highlight:
                PushIfMeaningful(Spotlight(RectFrom(startPx, endPx), ellipse: false));
                break;

            case EditorTool.Spotlight:
                PushIfMeaningful(Spotlight(RectFrom(startPx, endPx), ellipse: true));
                break;

            // 画笔高亮（v0.4.1 Task 11）：像马赛克/画笔擦除一样靠涂抹。
            //
            // ⚠ 这里**不用 PushIfMeaningful**：Bounds 是「轨迹包围盒外扩半径」，
            // 一个 5px 的一抖手也会得到 33×33 的 Bounds（半径 14 外扩两遍），
            // 判据恒成立 → 单击就会给整图压暗、只留一个 28px 的亮点。
            // 改用**真实轨迹长度**：连一个笔刷直径都没涂满的轨迹视为误触。
            // （这与 Task 9 测量族改「真实臂长」是同一个道理，只是这里用轨迹跨度。）
            case EditorTool.PenHighlight:
                if (_penHighlightPoints is { Count: > 0 })
                {
                    var candidate = new PenHighlightAnnotation(
                        _penHighlightPoints.ToList(), PenHighlightRadius,
                        Color.FromRgb(0x1A, 0x1A, 0x1A), SpotlightOpacity, MosaicBlock);

                    // 跨度判据：包围盒至少要比一个笔刷直径大，才算"真的涂了一段"。
                    // 单点轨迹的 Bounds 是 2r×2r，正好等于直径，仍然会被丢——
                    // 一次点击不该把整张图压暗。
                    if (candidate.Bounds.Width > PenHighlightRadius * 2
                        || candidate.Bounds.Height > PenHighlightRadius * 2)
                    {
                        _annotations.Push(candidate);
                        UpdateUndoButtons();
                    }
                }
                _penHighlightPoints = null;
                break;

            // ---- v0.4.1 擦除族（Task 6）----
            // 擦除不是涂白：它只是让框内其它标注在烘焙时被剔除，撤销掉就会重新出现。
            // 所以这里用的还是 PushIfMeaningful——"太小就丢弃"的判据一样成立。
            case EditorTool.RectEraser:
                // v0.5.1：带上源图快照，预览才能"擦掉后露出原图"。
                PushIfMeaningful(new RectEraserAnnotation(RectFrom(startPx, endPx), EnsureFrame()));
                break;

            case EditorTool.PenEraser:
                // 单点轨迹擦不掉任何东西（没有线段可覆盖标注中心），等同误触，直接丢弃。
                if (_penEraserPoints is { Count: > 1 })
                {
                    // v0.5.1：带上源图快照，沿轨迹露出原图。
                    _annotations.Push(new PenEraserAnnotation(
                        _penEraserPoints.ToList(), PenEraserRadius, EnsureFrame()));
                    UpdateUndoButtons();
                }
                _penEraserPoints = null;
                break;

            // ---- v0.4.1 滤镜族（Task 7）----
            // 滤镜改的是**像素**：松手就整块处理。强度固定 0.6（不做 UI）。
            case EditorTool.RectFilter:
                PushIfMeaningful(new RectFilterAnnotation(
                    RectFrom(startPx, endPx), _filterKind, FilterStrength));
                break;

            case EditorTool.PenFilter:
                // 与画笔擦除同理：单点轨迹没有覆盖范围，视为误触丢弃。
                if (_penFilterPoints is { Count: > 1 })
                {
                    _annotations.Push(new PenFilterAnnotation(
                        _penFilterPoints.ToList(), PenFilterRadius, _filterKind, FilterStrength));
                    UpdateUndoButtons();
                }
                _penFilterPoints = null;
                break;

            // ---- v0.4.1 说明性标注族（Task 8）----
            // 对话气泡：拖出的框是**椭圆主体**，尾巴尖固定在主体正下方。
            // 主体太小时 PushIfMeaningful 会丢弃（与其它工具同一判据）。
            case EditorTool.ChatBubble:
            {
                var body = RectFrom(startPx, endPx);
                // 尾巴长度 = 主体高度的 25%（至少 12 像素，太短看不出是尾巴）。
                var tailLength = Math.Max(12, body.Height * 0.25);
                PushIfMeaningful(new BubbleAnnotation(
                    body,
                    new Point(body.X + body.Width / 2, body.Y + body.Height + tailLength),
                    // 仍传当前画笔色：编辑器色板对所有工具生效是既有行为，
                    // 不能因为对齐源码默认值就把它变成"气泡不能用色板"。
                    // 源码默认色 #216BA5 落在 BubbleAnnotation 的构造默认值上，
                    // 走无参路径（或不传 color）时生效。
                    _color));
                break;
            }

            // 括号包注：拖框，竖直版（左右两侧括住）。
            case EditorTool.Bracket:
                PushIfMeaningful(new BracketAnnotation(
                    RectFrom(startPx, endPx), BracketOrientation.Vertical, _color));
                break;

            // ---- v0.4.1 测量族（Task 9）----
            // 测距：一次拖拽 = 一条线段。单位取工具条的当前值，decimals 用默认策略
            // （px 0 位、其它 2 位），不另做小数位 UI。
            //
            // ⚠ 这里**不能**走 PushIfMeaningful：它的判据是 Bounds 宽高 >= 3，
            // 而测距的 Bounds 是「两端点外扩 20px」（简报指定），最小也有 40×40，
            // 判据恒成立——单击一下就会留下一个 "0 px" 的标注。
            // 所以测距改用**线段本身的长度**当判据：太短即视为误触。
            case EditorTool.Distance:
            {
                var d = new DistanceAnnotation(startPx, endPx, _color, _distanceUnit);
                if (d.LengthPx >= MinMeasureLengthPx)
                {
                    _annotations.Push(d);
                    UpdateUndoButtons();
                }
                break;
            }

            // 测角：**两段拖拽**。第一段记下顶点与第一条臂；第二段落点即第二臂端点。
            // 两段都没成标注之前，图上只有虚线预览，不进撤销栈。
            // 三段坐标全部是**原图像素**（与 AngleAnnotation 的构造参数口径一致），
            // 预览时再各自换算到画布，不要在这里混用两种坐标系。
            //
            // 同样不走 PushIfMeaningful（Bounds 外扩 40px 恒过判据），改用臂长：
            // 两条臂都够长才算量出了一个角，否则丢弃。
            case EditorTool.Angle:
                if (_angleVertexPx is null)
                {
                    // 第一段：起点是顶点，终点是第一条臂。
                    _angleVertexPx = new Vec2(startPx.X, startPx.Y);
                    _angleArmPx = new Vec2(endPx.X, endPx.Y);
                }
                else
                {
                    // 第二段：顶点沿用第一段，第二条臂 = 本段落点。
                    var vertex = _angleVertexPx.Value;
                    var armA = _angleArmPx!.Value;

                    var armALen = Measurement.Distance(vertex, armA);
                    var armBLen = Measurement.Distance(
                        vertex, new Vec2(endPx.X, endPx.Y));

                    if (armALen >= MinMeasureLengthPx && armBLen >= MinMeasureLengthPx)
                    {
                        _annotations.Push(new AngleAnnotation(
                            new Point(vertex.X, vertex.Y),
                            new Point(armA.X, armA.Y),
                            endPx,
                            _color));
                        UpdateUndoButtons();
                    }

                    // 无论成立与否都清空：第二段拖完这一轮就结束了，不许残留半成品。
                    _angleVertexPx = null;
                    _angleArmPx = null;
                }
                break;

            // ---- v0.4.1 放大镜族（Task 10）----
            // 放大镜：按下点是**圆心**，拖到松手处的距离是**半径**。
            // 引线指向按下点自身（圆心）——松手时镜片盖住了真正被放大的地方，
            // 引线画到圆心会穿过镜片内容，所以指向"圆心"在语义上才说得通：
            // 用户拖的是"我要放大这里"，而这里就是圆心。
            //
            // 半径夹在 [MinMagnifierRadius, MaxMagnifierRadius]：太小镜片里没内容，
            // 太大等于盖住整图。判据同样不能用 PushIfMeaningful（Bounds 至少
            // 2×MinRadius = 24 宽高，恒过 <3 的判据），改用真实半径。
            case EditorTool.Magnifier:
            {
                var dx = endPx.X - startPx.X;
                var dy = endPx.Y - startPx.Y;
                var r = Math.Sqrt(dx * dx + dy * dy);
                if (r >= MinMagnifierRadius)
                {
                    _annotations.Push(new MagnifierAnnotation(
                        startPx,
                        Math.Min(MaxMagnifierRadius, r),
                        MagnifierFactor,
                        _color,
                        startPx));
                    UpdateUndoButtons();
                }
                break;
            }
        }

        RedrawInk(null, null);
    }

    private static Rect RectFrom(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>
    /// 构造聚光灯/高亮标注。
    ///
    /// 图像像素宽高必须**在构造时就带上**（Ruling R1）：渲染时外框要用它乘缩放，
    /// 不能拿 <c>layer</c> 的布局尺寸反推——未布局时那是 0，算出来外框是 NaN。
    ///
    /// 暗度固定 0.64：过暗会让用户看不清原图，过亮则"聚"不起来。
    /// </summary>
    private SpotlightAnnotation Spotlight(Rect hole, bool ellipse) =>
        new(hole, ellipse, Color.FromRgb(0x1A, 0x1A, 0x1A),
            SpotlightOpacity, _source.PixelWidth, _source.PixelHeight);

    // ---------------- 水印工具 ----------------

    /// <summary>
    /// 放一层水印：铺满整图（注意是**整图**，不是"落点附近"）。
    ///
    /// 单击即放置、不需要拖：水印的位置没有意义——它本来就要铺满整张图。
    /// 图像像素尺寸必须**在构造时带上**（Ruling R1）：预览阶段拿不到真实图尺寸，
    /// <c>layer.Width</c> 是画布 DIP 宽度、未布局时还是 0/NaN。
    ///
    /// 不走 <c>PushIfMeaningful</c>：水印的 Bounds 是"极大矩形"，任何判据都恒过；
    /// 它也没有"太小"的形态。重复点击会叠加多层水印——这与其它工具一致（用户可撤销）。
    /// </summary>
    private void PlaceWatermark()
    {
        _annotations.Push(new WatermarkAnnotation(
            DefaultWatermarkText,
            // **v0.5.0 对齐 Snow Shot**：源码 SnowCanvasWatermarkConfig::color 默认
            // 纯黑 (0,0,0,255)。水印不跟随当前画笔色——它是"盖章"性质，不是"画"。
            WatermarkColor,
            WatermarkFontSize,
            WatermarkOpacity,
            WatermarkStepX,
            WatermarkStepY,
            WatermarkAngle,
            _source.PixelWidth,
            _source.PixelHeight));
        UpdateUndoButtons();
        RedrawInk(null, null);
    }

    /// <summary>
    /// 惰性把源图转成 BGRA 像素 + 位图快照（v0.5.1），供马赛克/橡皮擦预览共用。
    ///
    /// 只在首次用到时转一次。转失败（内存不足、格式异常）就保持 null，
    /// 两条预览各自退回占位画法——不能因为"预览优化"把画标注这件事弄挂。
    ///
    /// 返回当前快照（可能为 null），调用方直接拿去传给标注构造函数。
    /// </summary>
    private SourceFrame? EnsureFrame()
    {
        if (_frame is not null) return _frame;

        try
        {
            _frame = SourceFrame.FromBitmap(_source);
        }
        catch (Exception ex)
        {
            // 只记类型不记堆栈：这条日志在拖动路径上，不需要噪音。
            Hangline.Diagnostics.Log.Debug(
                $"源图快照失败（马赛克/橡皮预览退回占位画法）：{ex.GetType().Name}");
            _frame = null;
        }

        return _frame;
    }

    /// <summary>
    /// 收集列表里所有擦除标注的区域（v0.5.1），与 <see cref="AnnotationRenderer"/> 同一口径。
    /// 没有擦除标注时返回空列表，让 <see cref="EraseMask.Filter"/> 走"原样返回"的快路径。
    /// </summary>
    private static IReadOnlyList<EraseRegion> ErasersOf(IReadOnlyList<Annotation> annotations)
    {
        var regions = new List<EraseRegion>();
        foreach (var a in annotations)
        {
            if (a is EraserAnnotation e) regions.Add(e.ToRegion());
        }
        return regions;
    }

    /// <summary>
    /// 「标注 + 它在快照里的原始下标」的薄包装。
    ///
    /// 为什么不是 <c>(Annotation, int)</c> 元组：<see cref="EraseMask.Filter{T}"/> 有
    /// <c>T : class</c> 约束（它要判断 null），元组是值类型，过不了。
    /// 用引用类型包一层即可，同时让"原始下标"这件事在类型上显式存在。
    /// </summary>
    private sealed record IndexedAnnotation(Annotation Annotation, int OriginalIndex);

    /// <summary>
    /// 算出真正要画的标注（v0.5.1），并带回每项的**原始下标**。
    ///
    /// 带回原始下标是因为选中高亮（<see cref="_selectedIndices"/>）按原始下标判断，
    /// 而剔除会让下标错位——过滤后直接用 i 会高亮错的标注。
    ///
    /// 剔除逻辑必须与 <see cref="AnnotationRenderer.Bake"/> 完全一致：
    /// 同一个 <see cref="EraseMask.Filter"/>、同一个"水印不可擦"判据、
    /// 同样在最后去掉擦除标注自身。否则预览与烘焙会不一致。
    ///
    /// 实现上先把「标注 + 原始下标」包成对象再交给 Filter：
    /// Filter 保序，所以包装里的下标天然跟着走，不需要事后按引用反查
    /// （反查既慢，也依赖"Filter 返回的就是原对象"这个隐含前提）。
    /// </summary>
    private static List<(Annotation Annotation, int OriginalIndex)> ResolveVisible(
        IReadOnlyList<Annotation> snapshot, IReadOnlyList<EraseRegion> eraseRegions)
    {
        var pairs = new List<IndexedAnnotation>(snapshot.Count);
        for (var i = 0; i < snapshot.Count; i++)
        {
            pairs.Add(new IndexedAnnotation(snapshot[i], i));
        }

        // 没有擦除标注：只去掉擦除标注自身（它们本来就不画）。
        // 走这条快路径与烘焙的 erasers.Count == 0 分支语义一致。
        IReadOnlyList<IndexedAnnotation> kept = pairs;
        if (eraseRegions.Count > 0)
        {
            kept = EraseMask.Filter(
                pairs,
                eraseRegions,
                p => new Rect2(
                    p.Annotation.Bounds.X, p.Annotation.Bounds.Y,
                    p.Annotation.Bounds.Width, p.Annotation.Bounds.Height),
                // 水印显式不可擦除——与 AnnotationRenderer.Bake 的同一判据。
                p => p.Annotation is WatermarkAnnotation);
        }

        var result = new List<(Annotation, int)>(kept.Count);
        foreach (var p in kept)
        {
            // 擦除标注自身不画：它的边界提示由 RenderHint 单独补。
            if (p.Annotation is EraserAnnotation) continue;
            result.Add((p.Annotation, p.OriginalIndex));
        }
        return result;
    }

    private void PushIfMeaningful(Annotation a)
    {
        if (a.Bounds.Width < 3 || a.Bounds.Height < 3) return;
        _annotations.Push(a);
        UpdateUndoButtons();
    }

    // ---------------- 序号工具 ----------------

    /// <summary>
    /// 在画布点 <paramref name="canvasPoint"/> 处放一个序号徽章。
    ///
    /// 位置先换算成原图像素并**裁剪到图像范围内**：Uniform 显示时图片四周有黑边，
    /// 点在黑边上本来会留下一个完全看不见的越界徽章（M-2），裁掉更符合直觉。
    /// 压栈走 <see cref="PushIfMeaningful"/>，与其它工具共用"太小就丢弃"的判据。
    /// </summary>
    private void PlaceSerialNumber(Point canvasPoint)
    {
        var sp = ToSourcePixel(canvasPoint);
        var x = Math.Min(Math.Max(sp.X, 0), _source.PixelWidth);
        var y = Math.Min(Math.Max(sp.Y, 0), _source.PixelHeight);

        PushIfMeaningful(new SerialNumberAnnotation(
            NextSerialNumber(), x, y, BadgeShape.OutlinedCircle, _color, SerialDiameter));
        RedrawInk(null, null);
    }

    /// <summary>
    /// 取下一个序号：把栈内已有徽章的编号收集起来，交给 Core 的纯函数算（Ruling R5b）。
    ///
    /// 这里**不维护**跨调用的计数器。撤销掉的号会被重新使用：
    /// 连点 1/2/3 撤销两次后栈是 [1]，下一步得 2——连续、不重号、无空洞。
    /// 撤销的若不是序号（栈仍是 [1,2,3]），自然得 4，同样正确。
    /// </summary>
    private long NextSerialNumber()
    {
        var numbers = new List<long>();
        foreach (var a in _annotations.Snapshot())
        {
            if (a is SerialNumberAnnotation sn) numbers.Add(sn.Number);
        }
        return SerialNumberSequence.Next(numbers);
    }

    // ---------------- 文字工具 ----------------

    private void PromptText(Point canvasPoint)
    {
        var box = new TextBox
        {
            Width = Math.Min(400, Math.Max(120, CanvasHost.Width - canvasPoint.X - 20)),
            FontSize = 18,
            Padding = new Thickness(4),
            Background = Brushes.White,
            Foreground = new SolidColorBrush(_color),
            BorderThickness = new Thickness(1),
            BorderBrush = Brushes.Gray,
        };
        Canvas.SetLeft(box, Math.Max(0, canvasPoint.X));
        Canvas.SetTop(box, Math.Max(0, canvasPoint.Y));
        InkLayer.Children.Add(box);
        box.Focus();

        void Commit()
        {
            var text = box.Text.Trim();
            InkLayer.Children.Remove(box);
            if (text.Length == 0) return;

            var sp = ToSourcePixel(canvasPoint);
            _annotations.Push(new TextAnnotation(text, sp.X, sp.Y, _fontSize, _color));
            UpdateUndoButtons();
            RedrawInk(null, null);
        }

        box.KeyDown += (_, ev) =>
        {
            if (ev.Key == Key.Enter) { Commit(); ev.Handled = true; }
            else if (ev.Key == Key.Escape) { InkLayer.Children.Remove(box); ev.Handled = true; }
        };
        box.LostFocus += (_, _) => Commit();
    }

    // ---------------- 绘制 ----------------

    private void RedrawInk(
        List<Vec2>? tentativePen,
        Point? tentativeEnd,
        List<Vec2>? tentativeMosaic = null,
        List<Vec2>? tentativePenEraser = null,
        List<Vec2>? tentativePenFilter = null,
        List<Vec2>? tentativePenHighlight = null)
    {
        var keepTextBoxes = InkLayer.Children.OfType<TextBox>().ToList();
        InkLayer.Children.Clear();
        foreach (var tb in keepTextBoxes) InkLayer.Children.Add(tb);

        var (imgRect, scale) = ImageDisplayRect();

        // 已提交的标注。
        //
        // v0.5.0 阶段四：Select 拖动中用**平移后的副本**画（不改 _annotations），
        // 于是用户拖动时看到的就是松手后落定的位置，且撤销栈只有一步。
        var snapshotForRender = _annotations.Snapshot();
        var previewingDrag = _tool == EditorTool.Select
            && _dragging
            && _marqueeStart is null
            && _selectedIndices.Count > 0
            && (Math.Abs(_dragDelta.X) > 0 || Math.Abs(_dragDelta.Y) > 0);

        // v0.5.1：**擦除的可见性靠"不画"，不能靠"盖住"**。
        //
        // 烘焙用的是 EraseMask.Filter：按中心点**无条件剔除**所有被覆盖的标注，
        // 与层序无关。而画布是按栈序绘制的——若在栈序中间插一张原图贴图去遮挡，
        // 只有**早于**擦除框的标注会被盖住，晚于它的仍画在贴图之上
        // （实测：栈序 [A, 贴图, B] 里 B 会残留）。预览与烘焙立刻不一致。
        //
        // 这里复用烘焙的同一套剔除：被剔除的标注**不画**。画布底层本来就是原图
        // （Preview 那张 Image），所以"不画"就等于"露出原图"，与烘焙严格等价，
        // 还省掉了 CroppedBitmap 与坐标换算。
        var eraseRegions = ErasersOf(snapshotForRender);

        // 要绘制的标注 + 它们在 snapshotForRender 里的**原始下标**。
        // 原始下标必须留着：选中高亮按它判断，过滤后下标会错位。
        var toRender = ResolveVisible(snapshotForRender, eraseRegions);

        foreach (var (annotation, originalIndex) in toRender)
        {
            var a = annotation;
            if (previewingDrag && _selectedIndices.Contains(originalIndex))
            {
                a = a.Translate(_dragDelta.X, _dragDelta.Y);
            }
            a.Render(InkLayer, imgRect.X, imgRect.Y, scale);
        }

        // 已提交擦除区的**极淡边界提示**（v0.5.1）。
        //
        // "不画"已经让原图露出来了，但用户仍需要知道自己之前在哪擦过（否则想调整只能试撤销）。
        // 只画淡虚线边、**不填任何颜色**——一填色就又变回"盖住原图"的旧观感了。
        foreach (var a in snapshotForRender)
        {
            if (a is EraserAnnotation e)
            {
                e.RenderHint(InkLayer, imgRect.X, imgRect.Y, scale);
            }
        }

        // 矩形类的拖动预览（矩形 / 矩形擦除 / 矩形滤镜）。
        // 箭头**不在**这里：它有自己的真实预览（见下方，Task 11），
        // 原来的虚线**矩形**框对箭头毫无意义（箭头不是矩形）。
        //
        // v0.5.1：矩形擦除**不走**这条虚线路径，改走下面的"露出原图"预览
        // （蓝虚线正是用户抱怨的荧光笔观感）。
        if (_dragging && tentativeEnd is not null &&
            (_tool == EditorTool.Rect || _tool == EditorTool.RectFilter))
        {
            var rect = RectFrom(_dragStart, tentativeEnd.Value);
            // 矩形滤镜的预览用它的提示色（不是当前画笔色）：提示"这块会被处理"，
            // 与已提交的框保持同一颜色，松手时才不会突然变样。
            var strokeColor = _tool switch
            {
                EditorTool.RectFilter => FilterAnnotation.HintColor,
                _ => _color,
            };
            var preview = new Rectangle
            {
                Width = rect.Width,
                Height = rect.Height,
                Stroke = new SolidColorBrush(strokeColor),
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(preview, rect.X);
            Canvas.SetTop(preview, rect.Y);
            InkLayer.Children.Add(preview);
        }

        // 矩形擦除拖动预览（v0.5.1）：**直接把原图那块铺回去**。
        //
        // 走 RectEraserAnnotation 的同一个渲染函数：预览的框和松手后提交的标注
        // 用完全相同的画法，于是松手时画面不变——这正是"所见即所得"。
        if (_dragging && tentativeEnd is not null && _tool == EditorTool.RectEraser)
        {
            new RectEraserAnnotation(
                    RectFrom(ToSourcePixel(_dragStart), ToSourcePixel(tentativeEnd.Value)),
                    EnsureFrame())
                .Render(InkLayer, imgRect.X, imgRect.Y, scale);
        }

        // 箭头拖动预览（v0.4.1 Task 11）：**直接复用 ArrowAnnotation.Render**，
        // 于是拖动时看到的头型/线型与松手后落定的成图完全一致。
        // 这比旧的虚线矩形框正确得多——用户换到空心三角时能在拖动中就看见。
        // 代价是每帧一个临时对象，与测距预览同一个取舍（可接受）。
        if (_dragging && tentativeEnd is not null && _tool == EditorTool.Arrow)
        {
            var from = ToSourcePixel(_dragStart);
            var to = ToSourcePixel(tentativeEnd.Value);
            new ArrowAnnotation(from, to, _color, _arrowhead, _strokeStyle)
                .Render(InkLayer, imgRect.X, imgRect.Y, scale);
        }

        // v0.4.1 形状族 / 高亮族的拖动预览：用同样的虚线框，让用户看到将要框住的区域
        if (_dragging && tentativeEnd is not null &&
            (_tool == EditorTool.Shape || _tool == EditorTool.Ellipse ||
             _tool == EditorTool.Diamond || _tool == EditorTool.Bubble ||
             _tool == EditorTool.Highlight || _tool == EditorTool.Spotlight ||
             _tool == EditorTool.ChatBubble || _tool == EditorTool.Bracket))
        {
            var rect = RectFrom(_dragStart, tentativeEnd.Value);
            var ellipse = _tool is EditorTool.Ellipse or EditorTool.Spotlight or EditorTool.ChatBubble;
            Shape preview = ellipse
                ? new Ellipse { Width = rect.Width, Height = rect.Height }
                : new Rectangle { Width = rect.Width, Height = rect.Height };
            preview.Stroke = new SolidColorBrush(_color);
            preview.StrokeThickness = 1.5;
            preview.StrokeDashArray = new DoubleCollection { 4, 3 };
            preview.IsHitTestVisible = false;
            Canvas.SetLeft(preview, rect.X);
            Canvas.SetTop(preview, rect.Y);
            InkLayer.Children.Add(preview);
        }

        // 画笔预览
        if (_dragging && _tool == EditorTool.Pen && tentativePen is { Count: > 1 })
        {
            var sp = StrokePoints.Simplify(tentativePen, 4.0);
            var poly = new Polyline
            {
                Stroke = new SolidColorBrush(_color),
                StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            };
            foreach (var pt in sp)
            {
                var c = ToCanvasPoint(pt.X, pt.Y);
                poly.Points.Add(c);
            }
            InkLayer.Children.Add(poly);
        }

        // 画笔擦除拖动预览（v0.5.1）：沿轨迹**把原图裁成一条带铺回去**。
        //
        // 走 PenEraserAnnotation 的同一个渲染函数，于是拖动时看到的就是松手后的效果。
        // 这里刻意**不再**画半透明宽虚线——那正是用户说的"像荧光笔"。
        if (_dragging && _tool == EditorTool.PenEraser && tentativePenEraser is { Count: > 1 })
        {
            new PenEraserAnnotation(tentativePenEraser, PenEraserRadius, EnsureFrame())
                .Render(InkLayer, imgRect.X, imgRect.Y, scale);
        }

        // 马赛克预览（v0.5.1）：**直接画真实像素化结果**，不再是灰块占位。
        //
        // 复用 MosaicAnnotation.Render：它逐块调 MosaicSampler 取平均色，
        // 与烘焙阶段的 AnnotationRenderer.PixelateRect 是同一个函数。
        if (_dragging && _tool == EditorTool.Mosaic && tentativeMosaic is { Count: > 0 })
        {
            new MosaicAnnotation(tentativeMosaic, MosaicRadius, MosaicBlock, EnsureFrame())
                .Render(InkLayer, imgRect.X, imgRect.Y, scale);
        }

        // 画笔滤镜预览（v0.4.1 Task 7）：沿轨迹画淡紫宽虚线，表示"这条带会被施加滤镜"。
        // 用线段而不是块，因为块可能有上千个，逐块建 Rectangle 会拖慢拖动重绘。
        if (_dragging && _tool == EditorTool.PenFilter && tentativePenFilter is { Count: > 1 })
        {
            var poly = new Polyline
            {
                Stroke = new SolidColorBrush(FilterAnnotation.HintColor),
                StrokeThickness = Math.Max(1.5, 2 * PenFilterRadius * scale),
                StrokeDashArray = new DoubleCollection { 5, 4 },
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
            };
            foreach (var pt in tentativePenFilter)
            {
                var c = ToCanvasPoint(pt.X, pt.Y);
                poly.Points.Add(c);
            }
            InkLayer.Children.Add(poly);
        }

        // 画笔高亮预览（v0.4.1 Task 11）：**复用 PenHighlightAnnotation.Render**，
        // 于是"拖动时看到的带"与"烘焙后真正保持明亮的区域"是同一份几何
        // （预览的线宽 = 2×半径，即真实的带；不是块）。
        //
        // 为什么预览不真画暗幕：预览拿不到图在画布上的显示矩形——本类的构造参数里
        // 没有原图尺寸（SpotlightAnnotation 有，是因为它的洞只能由外框定义）。
        // 用 layer 布局尺寸反推在未布局时是 0/NaN，用固定大魔数会画到图外
        // （Task 5 简报明确标过这个 ⚠）。所以沿用画笔擦除/画笔滤镜的既有做法：
        // 画一条半透明亮色宽带提示"这条带会保持明亮"，松手后像素级兑现。
        if (_dragging && _tool == EditorTool.PenHighlight
            && tentativePenHighlight is { Count: > 0 })
        {
            new PenHighlightAnnotation(
                tentativePenHighlight, PenHighlightRadius,
                Color.FromRgb(0x1A, 0x1A, 0x1A), SpotlightOpacity, MosaicBlock)
                .Render(InkLayer, imgRect.X, imgRect.Y, scale);
        }

        // 放大镜拖动预览（v0.4.1 Task 10）：按下点固定为圆心，预览圈跟着鼠标长大。
        // 只画一个圆 + 半径提示，**不做实际放大**：预览阶段手里只有原图的屏幕缩放副本，
        // 实时抠图会闪、会慢；真放大在确认烘焙时做（见 AnnotationRenderer.Bake 的 2b 段）。
        if (_dragging && tentativeEnd is not null && _tool == EditorTool.Magnifier)
        {
            var dx = tentativeEnd.Value.X - _dragStart.X;
            var dy = tentativeEnd.Value.Y - _dragStart.Y;
            var r = Math.Min(MaxMagnifierRadius, Math.Sqrt(dx * dx + dy * dy));
            if (r > 0)
            {
                var preview = new Ellipse
                {
                    Width = r * 2,
                    Height = r * 2,
                    Stroke = new SolidColorBrush(_color),
                    StrokeThickness = 1.5,
                    StrokeDashArray = new DoubleCollection { 4, 3 },
                    Fill = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(preview, _dragStart.X - r);
                Canvas.SetTop(preview, _dragStart.Y - r);
                InkLayer.Children.Add(preview);
            }
        }

        // 测距预览（v0.4.1 Task 9）：**直接复用 DistanceAnnotation 的 Render**，        // 于是拖动时看到的线段、端点横线、长度标签与松手后落定的成图完全一致，
        // 不会出现"松手时突然变形"。代价是每帧一个临时对象，可接受。
        if (_dragging && tentativeEnd is not null && _tool == EditorTool.Distance)
        {
            var from = ToSourcePixel(_dragStart);
            var to = ToSourcePixel(tentativeEnd.Value);
            new DistanceAnnotation(from, to, _color, _distanceUnit)
                .Render(InkLayer, imgRect.X, imgRect.Y, scale);
        }

        // 测角预览（v0.4.1 Task 9）：要走两段拖拽，所以有两种形态：
        //  a) 第一段还在拖（_angleVertexPx 为 null）：实时画「顶点 + 第一条臂」，
        //     否则用户拖第一段时屏幕上没有任何反馈，以为工具坏了。
        //  b) 第一段已落定（_angleVertexPx 有值）：把已完成的臂画成虚线（提示"还差一条"），
        //     第二段拖动时实时算角、实时显示标签（用户能边拖边读数）。
        if (_tool == EditorTool.Angle)
        {
            if (_angleVertexPx is not null && _angleArmPx is not null)
            {
                AddDashLine(
                    ToCanvasPoint(_angleVertexPx.Value.X, _angleVertexPx.Value.Y),
                    ToCanvasPoint(_angleArmPx.Value.X, _angleArmPx.Value.Y));

                if (_dragging && tentativeEnd is not null)
                {
                    var endPx = ToSourcePixel(tentativeEnd.Value);
                    new AngleAnnotation(
                        new Point(_angleVertexPx.Value.X, _angleVertexPx.Value.Y),
                        new Point(_angleArmPx.Value.X, _angleArmPx.Value.Y),
                        endPx,
                        _color).Render(InkLayer, imgRect.X, imgRect.Y, scale);
                }
            }
            else if (_dragging && tentativeEnd is not null)
            {
                // 第一段：起点是顶点，实时终点是第一条臂。
                AddDashLine(_dragStart, tentativeEnd.Value);
            }
        }

        // v0.5.0 阶段四：选中框 / 手柄 / 框选矩形 / 吸附参考线。
        // 放在**最后**画，保证它们压在所有标注之上（否则被标注盖住就看不见了）。
        // InkLayer.Children 在每次重绘开头就清空了，所以这些元素天然"可清掉"；
        // 换工具、选中变化、撤销重做都会走到这里重画一次。
        if (_tool == EditorTool.Select)
        {
            DrawSelectionAdorners();
        }
    }

    /// <summary>加一条虚线（画布坐标）：测角第一段拖拽完成后，第一条臂的"待续"提示。</summary>
    private void AddDashLine(Point a, Point b)
    {
        var line = new Line
        {
            X1 = a.X, Y1 = a.Y, X2 = b.X, Y2 = b.Y,
            Stroke = new SolidColorBrush(_color),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            IsHitTestVisible = false,
        };
        InkLayer.Children.Add(line);
    }

    // ---------------- 撤销 / 重做 ----------------

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        _annotations.Undo();
        // 撤销会改变长度/顺序，旧下标可能指向别的标注甚至越界——直接清掉选择，
        // 让用户重新选，比"框还挂在某个陌生人身上"安全得多。
        ClearSelection();
        UpdateUndoButtons();
        RedrawInk(null, null);
    }

    private void OnRedo(object sender, RoutedEventArgs e)
    {
        _annotations.Redo();
        ClearSelection();
        UpdateUndoButtons();
        RedrawInk(null, null);
    }

    private void UpdateUndoButtons()
    {
        BtnUndo.IsEnabled = _annotations.CanUndo;
        BtnRedo.IsEnabled = _annotations.CanRedo;
    }

    // ---------------- OCR ----------------

    private async void OnOcr(object sender, RoutedEventArgs e)
    {
        if (!OcrService.IsAvailable) return;

        try
        {
            Status.Text = "识别中…";
            var text = await OcrService.RecognizeAsync(_source);
            if (string.IsNullOrWhiteSpace(text))
            {
                Status.Text = "没识别到文字";
                return;
            }

            Status.Text = $"已识别 {text.Length} 字（已复制到剪贴板）";
            try { Clipboard.SetText(text); } catch { /* 剪贴板被占用不是错误 */ }

            // 结果也用一个小窗展示，方便用户挑一部分复制。
            var dlg = new Window
            {
                Title = "识别结果",
                Width = 560,
                Height = 380,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Content = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    AcceptsReturn = true,
                    Padding = new Thickness(8),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                },
            };
            dlg.Show();
        }
        catch (Exception ex)
        {
            Log.Error("编辑器 OCR 失败", ex);
            Status.Text = "识别失败";
        }
    }

    // ---------------- 确认 / 取消 ----------------

    private void OnConfirm(object sender, RoutedEventArgs e) => Confirm();
    private void OnCancel(object sender, RoutedEventArgs e) => Cancel();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;

        // ---- v0.5.0 阶段四：选择工具的快捷键 ----
        // 顺序很重要：Esc 在**有选中项**时只清选择，不能直接落到下面的「取消编辑」——
        // 用户按 Esc 十次有九次是想放弃这次拖动/选择，而不是丢掉整张编辑图。
        if (_tool == EditorTool.Select && (_selectedIndex >= 0 || _selectedIndices.Count > 0))
        {
            if (e.Key == Key.Delete || e.Key == Key.Back)
            {
                DeleteSelection();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                ClearSelection();
                RedrawInk(null, null);
                e.Handled = true;
                return;
            }
        }

        // Ctrl+A 全选：只对选择工具有意义（其它工具下"全选"没有任何可全选的东西）。
        if (_tool == EditorTool.Select
            && e.Key == Key.A
            && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            SelectAll();
            RedrawInk(null, null);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape) { Cancel(); e.Handled = true; }
        else if (e.Key == Key.Enter) { Confirm(); e.Handled = true; }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { OnUndo(null!, null!); e.Handled = true; }
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) { OnRedo(null!, null!); e.Handled = true; }
    }

    /// <summary>
    /// 删除选中项（Delete / Backspace）。
    ///
    /// 多选时**从后往前删**：每删一项后面的下标就少 1，倒序删才不会跳项。
    /// 走 <see cref="UndoStack{T}.RemoveAt"/>——它不进重做栈，删除后原本的"重做"
    /// 分支也一并作废（与 Push/Replace 的语义一致）。
    /// </summary>
    private void DeleteSelection()
    {
        var targets = _selectedIndices.Count > 0
            ? _selectedIndices.OrderByDescending(i => i).ToList()
            : (_selectedIndex >= 0 ? new List<int> { _selectedIndex } : new List<int>());

        if (targets.Count == 0) return;

        var deleted = false;
        foreach (var i in targets)
        {
            if (_annotations.RemoveAt(i)) deleted = true;
        }

        ClearSelection();
        if (deleted) UpdateUndoButtons();
        RedrawInk(null, null);
    }

    /// <summary>编辑确认后输出图缩到 70%（用户要求「缩小 30%」）。</summary>
    private const double OutputScale = 0.70;

    private void Confirm()
    {
        try
        {
            var baked = _annotations.Count == 0
                ? _source
                : AnnotationRenderer.Bake(_source, _annotations.Snapshot());

            _result = ScaleDown(baked, OutputScale);
        }
        catch (Exception ex)
        {
            Log.Error("烘焙标注失败，改用原图", ex);
            // 退回原图时也按同样比例缩放，保证「确认」的输出尺寸始终一致。
            try { _result = ScaleDown(_source, OutputScale); }
            catch { _result = _source; }
        }
        Close();
    }

    /// <summary>
    /// 把位图等比缩到 <paramref name="scale"/>（0.70 = 缩到 70%）。
    /// scale 非法（&lt;=0 或 &gt;=1）时原样返回。
    /// </summary>
    private static BitmapSource ScaleDown(BitmapSource src, double scale)
    {
        if (!(scale > 0) || scale >= 1.0) return src;

        // 极小图缩完可能不足 1 像素，TransformedBitmap 会得到 0 宽而抛，先兜住。
        var targetW = (int)Math.Round(src.PixelWidth * scale);
        var targetH = (int)Math.Round(src.PixelHeight * scale);
        if (targetW < 1 || targetH < 1) return src;

        var transformed = new TransformedBitmap(src, new ScaleTransform(scale, scale));
        transformed.Freeze();
        return transformed;
    }

    private void Cancel()
    {
        _result = null;
        Close();
    }
}

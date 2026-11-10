namespace Hangline.Core;

/// <summary>
/// 箭头头型（v0.4.1 Task 11 建立，v0.5.0 阶段一补全，照 Snow Shot 的 <c>SnowCanvasArrowhead</c>）。
///
/// **16 种全部有真实几何实现**（v0.5.0 起不再有占位）：
/// <list type="bullet">
///   <item><see cref="None"/>：不画头（数学上等价于直线）。</item>
///   <item><see cref="Arrow"/> / <see cref="Triangle"/>：实心三角（两者几何相同，保留三方兼容）。</item>
///   <item><see cref="TriangleOutline"/>：空心三角。</item>
///   <item><see cref="Bar"/>：过终点的横杠（一段开放线段）。</item>
///   <item><see cref="Dot"/> / <see cref="Circle"/>：实心圆。</item>
///   <item><see cref="Diamond"/> / <see cref="DiamondOutline"/>：实心 / 空心菱形。</item>
///   <item><see cref="CircleOutline"/>：空心圆（多边形近似，描边不填充）。</item>
///   <item><see cref="Square"/>：实心方块（前边过终点）。</item>
///   <item><see cref="IndentedTriangle"/>：尖端内凹的三角（燕尾的**反向**：凹口在尖端）。</item>
///   <item><see cref="InvertedTriangle"/>：倒三角（底边落在尖端，尖角朝后）。</item>
///   <item><see cref="CrowfootArrow"/>：单线鱼尾（一条斜线从尖端发散；对应 Snow Shot 的 <c>CrowfootOne</c>）。</item>
///   <item><see cref="CrowfootMany"/>：多线鱼尾（三条线从尖端发散；对应 Snow Shot 的 <c>CrowfootMany</c>）。</item>
///   <item><see cref="CrowfootBar"/>：鱼尾 + 一条横杠。</item>
///   <item><see cref="CrowfootCircle"/>：鱼尾 + 一个圆。</item>
/// </list>
///
/// ⚠ 命名说明：v0.4.1 建枚举时把 Snow Shot 的 <c>CrowfootOne</c> 写成了
/// <see cref="CrowfootArrow"/>（既有的 8 个已实现头型里没有它，所以改名零风险，
/// 但为了不破坏任何外部引用，这里**保留原名**并按 <c>CrowfootOne</c> 的语义实现）。
/// <see cref="CrowfootMany"/> 是 v0.5.0 **追加**的新值——只往末尾加，既有 16 个
/// 枚举值的序号一个没动，所以老数据/序列化全部兼容。
/// </summary>
public enum ArrowheadKind
{
    None,
    Arrow,
    Triangle,
    TriangleOutline,
    Bar,
    Dot,
    Circle,
    Diamond,

    // ---- v0.5.0 阶段一补齐的 8 种（v0.4.1 时是占位）----
    CircleOutline,
    DiamondOutline,
    Square,
    CrowfootArrow,
    CrowfootBar,
    CrowfootCircle,
    IndentedTriangle,
    InvertedTriangle,

    // ---- v0.5.0 对齐 Snow Shot 源码命名的鱼尾族 ----
    // 源码把鱼尾分成三种独立头型，这里照抄而非设别名：
    // 别名会让 switch 出现「同一数值两个分支」的不可达错误，也表达不了三者的几何差异。
    /// <summary>单线鱼尾（一条斜线）。</summary>
    CrowfootOne,

    /// <summary>多线鱼尾（中心 + 两条斜线）。</summary>
    CrowfootMany,

    /// <summary>按需要张开一条或多条线。</summary>
    CrowfootOneOrMany,
}

/// <summary>线型（v0.4.1 Task 11）。只有主轴用它；头本身永远实线（照 Snow Shot）。</summary>
public enum StrokeStyle
{
    Solid,
    Dashed,
    Dotted,
}

/// <summary>
/// 线型的虚线模式（纯逻辑，不进 WPF 的 <c>DashStyle</c>）。
///
/// 返回 <see langword="null"/> 表示实线；否则返回「画 n 空 m」的长度对。
/// 放在 Core 里是为了能单测——UI 层只是把它喂给 <c>DashStyle</c>，不再各自硬编码。
/// </summary>
public static class StrokeDash
{
    /// <summary>虚线：画 4、空 2（与工具条预览的虚线节奏一致）。</summary>
    public static readonly double[] Dashed = { 4.0, 2.0 };

    /// <summary>点线：画 1、空 2。</summary>
    public static readonly double[] Dotted = { 1.0, 2.0 };

    /// <summary>取该线型的模式；实线返回 null（调用方据此不设 DashStyle）。</summary>
    public static double[]? Pattern(StrokeStyle style) => style switch
    {
        StrokeStyle.Dashed => Dashed,
        StrokeStyle.Dotted => Dotted,
        _ => null,          // Solid 以及任何未知值都当实线
    };
}

/// <summary>
/// 一个头型的渲染描述：要么是一组点（多边形 / 折线），要么是一个圆。
///
/// - <see cref="Points"/>：头型的顶点。圆形头型（Dot / Circle）为空。
/// - <see cref="Filled"/>：是否填充（空心三角 / 空心菱形 / 空心圆 / 横杠 / 鱼尾为 false）。
/// - <see cref="IsCircle"/>：带头型里的圆（Dot / Circle / CrowfootCircle）为 true。
/// - <see cref="CircleDiameter"/>：圆的直径（**不是半径**，照 Snow Shot 的 <c>diameter</c>）。
/// - <see cref="IsOpen"/>：点是**开放折线**而不是闭合多边形（横杠 / 各鱼尾为 true）。
///   闭合多边形缺省为 false，所以既有构造点不受影响。
/// </summary>
/// <remarks>
/// ⚠ <see cref="IsCircle"/> 为 true 时 <see cref="Points"/> **不一定为空**：
/// <see cref="ArrowheadKind.CrowfootCircle"/> 同时带鱼尾（点）和圆。
/// 渲染方必须先画 <see cref="Points"/>、再画圆；只判 <c>IsCircle</c> 就早退会丢掉鱼尾。
/// </remarks>
public readonly record struct ArrowheadShape(
    IReadOnlyList<Vec2> Points,
    bool Filled,
    bool IsCircle,
    double CircleDiameter,
    bool IsOpen = false);

/// <summary>
/// 箭头头型的纯几何计算（v0.4.1 Task 11 建立，v0.5.0 阶段一补全）：不依赖 WPF，可脱离 UI 单测。
///
/// ⚠ **与既有的 <see cref="ArrowGeometry"/> 并存，不要互相替换**：
/// <see cref="ArrowGeometry.Head"/> 是 v0.3.2 的三角头（张角按 <c>tan</c> 从底边中点张开，
/// 有既有测试盯住它），本类是新语义（照 Snow Shot **绕终点旋转肩点**）。两者算法不同。
/// </summary>
public static class ArrowheadGeometry
{
    /// <summary>头型基准尺寸（照 Snow Shot 的 <c>get_arrowhead_size</c>）。</summary>
    public static double BaseSize(ArrowheadKind kind) => kind switch
    {
        ArrowheadKind.Arrow or ArrowheadKind.Triangle or ArrowheadKind.TriangleOutline
            or ArrowheadKind.Bar or ArrowheadKind.Square
            or ArrowheadKind.CrowfootArrow or ArrowheadKind.CrowfootOne
            or ArrowheadKind.CrowfootMany or ArrowheadKind.CrowfootOneOrMany
            or ArrowheadKind.CrowfootBar or ArrowheadKind.CrowfootCircle
            or ArrowheadKind.IndentedTriangle or ArrowheadKind.InvertedTriangle => 25.0,
        ArrowheadKind.Dot or ArrowheadKind.Circle or ArrowheadKind.CircleOutline
            or ArrowheadKind.Diamond or ArrowheadKind.DiamondOutline => 12.0,
        _ => 0.0,
    };

    /// <summary>
    /// 头型张角（照 Snow Shot 的 <c>get_arrowhead_angle</c>；圆类与方块无角度）。
    ///
    /// **三角类取 28°，不是 Snow Shot 的 20°**——这是刻意偏离参考实现。
    /// 原因：Snow Shot 的 20° 是「从肩点旋转的角度」，在 16px 头长下横向半宽只有
    /// <c>tan(20°)×16 ≈ 5.47px</c>；而本项目 v0.3.2 的老箭头用 <c>headAngleDeg: 28</c>，
    /// 半宽 <c>tan(28°)×16 ≈ 8.51px</c>。照抄 20° 会让默认箭头**肉眼可见地变窄 36%**，
    /// 这不是升级，是视觉回归（实测 5.47 vs 8.51）。
    /// 28° 与老箭头完全一致，保证「升级后默认箭头外观不变」。
    ///
    /// 鱼尾（Crowfoot*）也用 28°：这样斜线张角与三角头的肩点同源，
    /// 换头型时视觉重量不会突变。
    /// </summary>
    public static double BaseAngleDeg(ArrowheadKind kind) => kind switch
    {
        ArrowheadKind.Bar => 90.0,
        ArrowheadKind.Arrow or ArrowheadKind.Triangle or ArrowheadKind.TriangleOutline
            or ArrowheadKind.Diamond or ArrowheadKind.DiamondOutline
            or ArrowheadKind.CrowfootArrow or ArrowheadKind.CrowfootOne
            or ArrowheadKind.CrowfootMany or ArrowheadKind.CrowfootOneOrMany
            or ArrowheadKind.CrowfootBar or ArrowheadKind.CrowfootCircle
            or ArrowheadKind.IndentedTriangle or ArrowheadKind.InvertedTriangle => 28.0,
        _ => 0.0,       // 圆类 / 方块：不用角度
    };

    /// <summary>三角类尺寸相对 <see cref="BaseSize"/> 的默认比例（25 × 0.64 ≈ 16）。</summary>
    private const double DefaultSizeRatio = 0.64;

    /// <summary>圆类可见性下限（像素）。太小的圆看不见，三角类不设这个下限。</summary>
    private const double MinCircleDiameter = 6.0;

    /// <summary>空心圆的多边形边数（24 边形在 16px 直径下已经看不出棱角）。</summary>
    private const int CircleSegments = 24;

    /// <summary>内凹三角的凹点相对头长的退距比例（0.4 × 头长）。</summary>
    private const double IndentRatio = 0.40;

    /// <summary>内凹三角前端两个「爪」相对基准半宽的收窄比例。</summary>
    private const double IndentClawRatio = 0.80;

    /// <summary>鱼尾加圆时，圆的直径相对头长的比例（留出位置给鱼尾）。</summary>
    private const double CrowfootCircleRatio = 0.60;

    /// <summary>
    /// 头长相对主轴长度的上限比例：菱形族（有两个头长那么长）是四分之一，其余二分之一。
    /// </summary>
    /// <remarks>
    /// 抽成公开方法是因为 UI 层（<c>ArrowAnnotation.ShoulderOf</c>）要用**同一套夹取**
    /// 重算肩点；两边硬编码同一个常量迟早会漂移。
    /// </remarks>
    public static double MaxSizeRatio(ArrowheadKind kind) => kind switch
    {
        ArrowheadKind.Diamond or ArrowheadKind.DiamondOutline => 0.25,
        _ => 0.5,
    };

    /// <summary>
    /// 绕 <paramref name="around"/> 旋转 <paramref name="p"/> 若干度（**逆时针为正**，
    /// 即数学正方向；与 Snow Shot 的 <c>rotate_point</c> 同一语义）。
    ///
    /// 用「绕点旋转」而不是「沿法向量张开」是 Snow Shot 的做法：肩点到终点的距离
    /// 在旋转后保持不变，所以头长天然就是 <paramref name="size"/>，不用另算三角函数。
    /// </summary>
    public static Vec2 Rotate(Vec2 p, Vec2 around, double degrees)
    {
        var rad = degrees * Math.PI / 180.0;
        var cos = Math.Cos(rad);
        var sin = Math.Sin(rad);

        var dx = p.X - around.X;
        var dy = p.Y - around.Y;

        return new Vec2(
            around.X + dx * cos - dy * sin,
            around.Y + dx * sin + dy * cos);
    }

    /// <summary>
    /// 算出终点处的头型几何。
    /// </summary>
    /// <param name="fromX">箭头起点 X（只用来决定朝向）。</param>
    /// <param name="fromY">箭头起点 Y。</param>
    /// <param name="toX">箭头终点 X（头尖落在这一侧）。</param>
    /// <param name="toY">箭头终点 Y。</param>
    /// <param name="kind">头型；未定义值退化成 <see cref="ArrowheadKind.Arrow"/>。</param>
    /// <param name="size">
    /// 头长（像素）。传 0 或负数时用 <see cref="BaseSize"/> 的 0.64 倍（三角类约 16）。
    /// **尺寸会被夹到不超过主轴的一半**（菱形族是四分之一），
    /// 否则 10px 的短轴上会画出 30px 的头。
    /// </param>
    public static ArrowheadShape Head(
        double fromX, double fromY, double toX, double toY,
        ArrowheadKind kind, double size = 0)
    {
        // 未定义值（脏数据 / 未来的新头型）先归一化成 Arrow。
        kind = Normalize(kind);

        // None：明确"不要头"，返回空几何（不是退化三角）。
        if (kind == ArrowheadKind.None)
        {
            return new ArrowheadShape(Array.Empty<Vec2>(), false, false, 0.0);
        }

        var dx = toX - fromX;
        var dy = toY - fromY;
        var len = Math.Sqrt(dx * dx + dy * dy);

        // 尺寸解析。圆类有可见性下限；其余不设（短箭头上的小头才自然）。
        var resolved = size > 0 ? size : BaseSize(kind) * DefaultSizeRatio;
        if (HasCircle(kind)) resolved = Math.Max(MinCircleDiameter, resolved);

        // 零长度箭头：**先**拦在这里，绝不让下面的 dx/len 产生 NaN。
        // 退化成"终点处的一个点"：调用方要么画不出东西、要么画一个圆点，
        // 两种都不会抛，也不会在图上留下一坨畸形。
        if (len < 1e-9 || !double.IsFinite(len))
        {
            return HasCircle(kind)
                ? new ArrowheadShape(Array.Empty<Vec2>(), true, true, resolved)
                : new ArrowheadShape(new[] { new Vec2(toX, toY) }, false, false, 0.0);
        }

        // 单位方向（从起点指向终点）、左法向（‑uy, ux）与终点。
        var ux = dx / len;
        var uy = dy / len;
        var nx = -uy;
        var ny = ux;
        var endpoint = new Vec2(toX, toY);

        // 头长上限：菱形族是主轴四分之一（它有两个头长那么长），其余是二分之一。
        var minSize = Math.Min(resolved, len * MaxSizeRatio(kind));

        // 「肩点」：沿主轴从终点回退一个头长。所有非圆头型都由它**绕终点旋转**得出。
        var shoulder = new Vec2(toX - ux * minSize, toY - uy * minSize);

        // 沿主轴回退 d、沿法向偏移 w 的点。
        Vec2 At(double back, double lateral) =>
            new(toX - ux * back + nx * lateral, toY - uy * back + ny * lateral);

        // 张角对应的横向半宽；不用角度的头型（方块）不算这个值。
        var half = minSize * Math.Tan(BaseAngleDeg(kind) * Math.PI / 180.0);

        // 纯圆头型（Dot / Circle）：直径就是这个 minSize（照 Snow Shot 的 diameter 语义）。
        if (kind is ArrowheadKind.Dot or ArrowheadKind.Circle)
        {
            return new ArrowheadShape(Array.Empty<Vec2>(), true, true, minSize);
        }

        // 绕终点的旋转点：肩点逆时针 / 顺时针各转一个张角。
        var plus = Rotate(shoulder, endpoint, BaseAngleDeg(kind));
        var minus = Rotate(shoulder, endpoint, -BaseAngleDeg(kind));

        return kind switch
        {
            // 横杠：过终点、垂直主轴的一条线（angle=90 让肩点自转成法向端点）。
            ArrowheadKind.Bar =>
                new ArrowheadShape(new[] { plus, minus }, false, false, 0.0, IsOpen: true),

            // 菱形（实心 / 空心）：尖端 → 一侧 → 轴上的后顶点 → 另一侧。
            // 后顶点回退 2×minSize，所以整个菱形沿主轴长 2×minSize。
            // 空心只改 Filled，几何完全一致——切换时形状不跳。
            ArrowheadKind.Diamond or ArrowheadKind.DiamondOutline =>
                new ArrowheadShape(
                    new[]
                    {
                        endpoint,
                        plus,
                        At(minSize * 2, 0),
                        minus,
                    },
                    kind == ArrowheadKind.Diamond, false, 0.0),

            // 空心圆：多边形近似。**不是 IsCircle**——渲染层的 IsCircle 分支只画实心椭圆，
            // 表达不了「描边不填充」。
            ArrowheadKind.CircleOutline => new ArrowheadShape(
                CirclePolygon(endpoint, minSize / 2), false, false, 0.0),

            // 方块：前边过终点（与其它头型一样"咬住"终点），后边落在肩点上。
            // 边长 = minSize，横向半宽 = minSize/2，所以它是正方形而不是矩形。
            ArrowheadKind.Square => new ArrowheadShape(
                new[]
                {
                    At(minSize, -minSize / 2),
                    At(minSize, minSize / 2),
                    At(0, minSize / 2),
                    At(0, -minSize / 2),
                },
                true, false, 0.0),

            // 内凹三角：尖端处有一条向内凹的线（燕尾的**反方向**）。
            // 顶点顺序：后左 → 前左爪 → 凹点 → 前右爪 → 后右，闭合后就是那个凹口。
            ArrowheadKind.IndentedTriangle => new ArrowheadShape(
                new[]
                {
                    At(minSize, -half),
                    At(0, -half * IndentClawRatio),
                    At(minSize * IndentRatio, 0),
                    At(0, half * IndentClawRatio),
                    At(minSize, half),
                },
                true, false, 0.0),

            // 倒三角：底边两点直接落在终点上（垂直于主轴），尖角朝后。
            // 关键性质：没有任何顶点落在正尖端 (to) 上，所以视觉上明确「倒过来」。
            ArrowheadKind.InvertedTriangle => new ArrowheadShape(
                new[] { At(0, -half), At(0, half), At(minSize, 0) },
                true, false, 0.0),

            // 单线鱼尾：尖端 → 一条斜线外端。开放折线，不填充。
            // 取**上侧**（+half）：单线时必须固定一侧，否则同一图里两条鱼尾一上一下看着像坏了。
            ArrowheadKind.CrowfootArrow or ArrowheadKind.CrowfootOne => new ArrowheadShape(
                new[] { endpoint, At(minSize, half) },
                false, false, 0.0, IsOpen: true),

            // 多线鱼尾：左腿 → 尖端 → 右腿 → 尖端 → 沿主轴的收尾短竖线。
            // 4 段线画出「中心 + 两条斜线」三条从尖端发散出去的线，
            // 这正是 CrowfootMany 与 CrowfootOne（只有一条斜线）的区别。
            ArrowheadKind.CrowfootMany or ArrowheadKind.CrowfootOneOrMany => new ArrowheadShape(
                new[]
                {
                    At(minSize, -half),
                    endpoint,
                    At(minSize, half),
                    endpoint,
                    At(minSize, 0),          // 轴上的中心线：第三条发散线
                },
                false, false, 0.0, IsOpen: true),

            // 鱼尾 + 横杠：鱼尾三条发散线，末尾回到左腿外端形成那条横杠。
            ArrowheadKind.CrowfootBar => new ArrowheadShape(
                new[]
                {
                    At(minSize, -half),
                    endpoint,
                    At(minSize, half),
                    At(minSize, -half),      // 回到左腿外端 = 那条横杠
                },
                false, false, 0.0, IsOpen: true),

            // 鱼尾 + 圆：鱼尾是开放折线，圆由 IsCircle 表达（两者同时存在）。
            // 圆直径取头长的 0.6 倍，给鱼尾让出空间。
            ArrowheadKind.CrowfootCircle => new ArrowheadShape(
                new[] { At(minSize, -half), endpoint, At(minSize, half) },
                false, true, minSize * CrowfootCircleRatio, IsOpen: true),

            // 三角（实心 / 空心）。空心只影响 Filled，几何完全一致——
            // 这样切换头型时形状不跳，只是"填不填"变了。
            _ => new ArrowheadShape(
                new[] { endpoint, plus, minus },
                kind != ArrowheadKind.TriangleOutline, false, 0.0),
        };
    }

    /// <summary>以 <paramref name="centre"/> 为心、<paramref name="radius"/> 为半径的正多边形。</summary>
    private static IReadOnlyList<Vec2> CirclePolygon(Vec2 centre, double radius)
    {
        var pts = new Vec2[CircleSegments];
        for (var i = 0; i < CircleSegments; i++)
        {
            // 从正上方开始，顺时针一圈（方向不影响填充，只是让输出可预期）。
            var a = -Math.PI / 2 + 2 * Math.PI * i / CircleSegments;
            pts[i] = new Vec2(
                centre.X + radius * Math.Cos(a),
                centre.Y + radius * Math.Sin(a));
        }

        return pts;
    }

    /// <summary>该头型是否带圆（Dot / Circle / CrowfootCircle）。</summary>
    private static bool HasCircle(ArrowheadKind kind) =>
        kind is ArrowheadKind.Dot or ArrowheadKind.Circle or ArrowheadKind.CrowfootCircle;

    /// <summary>
    /// 把未定义的头型归一化成 <see cref="ArrowheadKind.Arrow"/>。
    /// v0.5.0 起 16 个枚举值**全部**是真实头型，所以它们原样返回；
    /// 只有越界的脏数据（例如 <c>(ArrowheadKind)999</c>）才退化。
    /// </summary>
    public static ArrowheadKind Normalize(ArrowheadKind kind) =>
        Enum.IsDefined(kind) ? kind : ArrowheadKind.Arrow;
}

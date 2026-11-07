namespace Sillshot.Core;

/// <summary>
/// 箭头头型（v0.4.1 Task 11，照 Snow Shot 的 <c>Arrowhead</c> 枚举）。
///
/// **本任务只实现 6 种**：<see cref="Arrow"/>（三角，既有外观）、<see cref="Triangle"/>
/// （同 Arrow，保留三方兼容）、<see cref="TriangleOutline"/>（空心三角）、
/// <see cref="Bar"/>（横杠）、<see cref="Dot"/>（小圆点）、<see cref="Circle"/>（圆）、
/// <see cref="Diamond"/>（菱形）。
///
/// 其余名字是**占位**：枚举先占住名字（否则以后加进来是破坏性变更），
/// <see cref="ArrowheadGeometry.Head"/> 遇到它们一律退化成 <see cref="Arrow"/>。
/// 退化而不是"什么都不画"是有意的：占位头型若画成空几何，用户会以为箭头消失。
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

    // ---- 以下全是占位（本任务不实现，渲染时按 Arrow 退化）----
    CircleOutline,
    DiamondOutline,
    Square,
    CrowfootArrow,
    CrowfootBar,
    CrowfootCircle,
    IndentedTriangle,
    InvertedTriangle,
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
/// - <see cref="Points"/>：头型的顶点。圆形头型为空。
/// - <see cref="Filled"/>：是否填充（空心三角与 Bar 为 false）。
/// - <see cref="IsCircle"/>：圆形头型（Dot / Circle）为 true。
/// - <see cref="CircleDiameter"/>：圆直径（**不是半径**，照 Snow Shot 的 <c>diameter</c>）。
/// </summary>
public readonly record struct ArrowheadShape(
    IReadOnlyList<Vec2> Points,
    bool Filled,
    bool IsCircle,
    double CircleDiameter);

/// <summary>
/// 箭头头型的纯几何计算（v0.4.1 Task 11）：不依赖 WPF，可脱离 UI 单测。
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
            or ArrowheadKind.Bar => 25.0,
        ArrowheadKind.Dot or ArrowheadKind.Circle or ArrowheadKind.Diamond => 12.0,
        _ => 0.0,
    };

    /// <summary>
    /// 头型张角（照 Snow Shot 的 <c>get_arrowhead_angle</c>；圆类无角度）。
    ///
    /// **三角类取 28°，不是 Snow Shot 的 20°**——这是刻意偏离参考实现。
    /// 原因：Snow Shot 的 20° 是「从肩点旋转的角度」，在 16px 头长下横向半宽只有
    /// <c>tan(20°)×16 ≈ 5.47px</c>；而本项目 v0.3.2 的老箭头用 <c>headAngleDeg: 28</c>，
    /// 半宽 <c>tan(28°)×16 ≈ 8.51px</c>。照抄 20° 会让默认箭头**肉眼可见地变窄 36%**，
    /// 这不是升级，是视觉回归（实测 5.47 vs 8.51）。
    /// 28° 与老箭头完全一致，保证「升级后默认箭头外观不变」。
    /// </summary>
    public static double BaseAngleDeg(ArrowheadKind kind) => kind switch
    {
        ArrowheadKind.Bar => 90.0,
        ArrowheadKind.Arrow or ArrowheadKind.Triangle or ArrowheadKind.TriangleOutline
            or ArrowheadKind.Diamond => 28.0,
        _ => 0.0,
    };

    /// <summary>三角类尺寸相对 <see cref="BaseSize"/> 的默认比例（25 × 0.64 ≈ 16）。</summary>
    private const double DefaultSizeRatio = 0.64;

    /// <summary>圆类可见性下限（像素）。太小的圆看不见，三角类不设这个下限。</summary>
    private const double MinCircleDiameter = 6.0;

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
    /// <param name="toX">箭头终点 X（头尖落在这里）。</param>
    /// <param name="toY">箭头终点 Y。</param>
    /// <param name="kind">头型；占位头型一律退化成 <see cref="ArrowheadKind.Arrow"/>。</param>
    /// <param name="size">
    /// 头长（像素）。传 0 或负数时用 <see cref="BaseSize"/> 的 0.64 倍（三角类约 16）。
    /// **尺寸会被夹到不超过主轴的一半**（菱形是四分之一），
    /// 否则 10px 的短轴上会画出 30px 的头。
    /// </param>
    public static ArrowheadShape Head(
        double fromX, double fromY, double toX, double toY,
        ArrowheadKind kind, double size = 0)
    {
        // 占位头型先归一化成 Arrow，后面所有分支就只认 7 种真实头型。
        kind = Normalize(kind);

        // None：明确"不要头"，返回空几何（不是退化三角）。
        if (kind == ArrowheadKind.None)
        {
            return new ArrowheadShape(Array.Empty<Vec2>(), false, false, 0.0);
        }

        var dx = toX - fromX;
        var dy = toY - fromY;
        var len = Math.Sqrt(dx * dx + dy * dy);

        // 尺寸解析。圆类有可见性下限；三角类不设（短箭头上的小头才自然）。
        var resolved = size > 0 ? size : BaseSize(kind) * DefaultSizeRatio;
        if (IsCircle(kind)) resolved = Math.Max(MinCircleDiameter, resolved);

        // 零长度箭头：**先**拦在这里，绝不让下面的 dx/len 产生 NaN。
        // 退化成"终点处的一个点"：调用方要么画不出东西、要么画一个圆点，
        // 两种都不会抛，也不会在图上留下一坨畸形。
        if (len < 1e-9 || !double.IsFinite(len))
        {
            return IsCircle(kind)
                ? new ArrowheadShape(Array.Empty<Vec2>(), true, true, resolved)
                : new ArrowheadShape(new[] { new Vec2(toX, toY) }, false, false, 0.0);
        }

        // 单位方向（从起点指向终点）与终点。
        var ux = dx / len;
        var uy = dy / len;
        var endpoint = new Vec2(toX, toY);

        // 头长上限：三角/横杠/圆类是主轴一半，菱形是四分之一（它有两个头长那么长）。
        var maxSize = len * (kind == ArrowheadKind.Diamond ? 0.25 : 0.5);
        var minSize = Math.Min(resolved, maxSize);

        // 「肩点」：沿主轴从终点回退一个头长。所有非圆头型都由它**绕终点旋转**得出。
        var shoulder = new Vec2(toX - ux * minSize, toY - uy * minSize);

        if (IsCircle(kind))
        {
            // 圆的直径就是这个 minSize（照 Snow Shot 的 diameter 语义 = 半径的两倍值）。
            return new ArrowheadShape(Array.Empty<Vec2>(), true, true, minSize);
        }

        var angle = BaseAngleDeg(kind);
        // 旋转方向：Snow Shot 取 -angle 与 +angle 两点，绕的是**终点**（不是肩点）。
        var plus = Rotate(shoulder, endpoint, angle);
        var minus = Rotate(shoulder, endpoint, -angle);

        return kind switch
        {
            // 横杠：过终点、垂直主轴的一条线（angle=90 让肩点自转成法向端点）。
            ArrowheadKind.Bar =>
                new ArrowheadShape(new[] { plus, minus }, false, false, 0.0),

            // 菱形：尖端 → 一侧 → 轴上的后顶点 → 另一侧。后顶点回退 2×minSize，
            // 所以整个菱形沿主轴长 2×minSize、横向宽 2×minSize×sin(angle)。
            ArrowheadKind.Diamond =>
                new ArrowheadShape(
                    new[]
                    {
                        endpoint,
                        plus,
                        new Vec2(toX - ux * minSize * 2, toY - uy * minSize * 2),
                        minus,
                    },
                    true, false, 0.0),

            // 三角（实心 / 空心）。空心只影响 Filled，几何完全一致——
            // 这样切换头型时形状不跳，只是"填不填"变了。
            _ => new ArrowheadShape(
                new[] { endpoint, plus, minus },
                kind != ArrowheadKind.TriangleOutline, false, 0.0),
        };
    }

    /// <summary>该头型是否是圆（Dot / Circle）。</summary>
    private static bool IsCircle(ArrowheadKind kind) =>
        kind is ArrowheadKind.Dot or ArrowheadKind.Circle;

    /// <summary>
    /// 把占位头型归一化成 <see cref="ArrowheadKind.Arrow"/>。
    /// 真实头型（含 None）原样返回。
    /// </summary>
    public static ArrowheadKind Normalize(ArrowheadKind kind) => kind switch
    {
        ArrowheadKind.None or ArrowheadKind.Arrow or ArrowheadKind.Triangle
            or ArrowheadKind.TriangleOutline or ArrowheadKind.Bar
            or ArrowheadKind.Dot or ArrowheadKind.Circle or ArrowheadKind.Diamond => kind,
        _ => ArrowheadKind.Arrow,       // 其余：占位，退化成三角
    };
}

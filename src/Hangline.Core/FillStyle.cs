namespace Hangline.Core;

/// <summary>
/// 填充样式（v0.5.0 阶段一 Task B），对齐 Snow Shot 的 <c>SnowCanvasFillStyle</c>：
/// 实心 / 仅描边 / 单向斜线（源码默认水平）/ 双向交叉斜线。
/// </summary>
public enum FillStyleKind
{
    /// <summary>实心填充。</summary>
    Solid,

    /// <summary>只描边，不填充。</summary>
    Border,

    /// <summary>只画单向平行线（默认水平方向）。</summary>
    Line,

    /// <summary>画双向交叉平行线（水平 + 垂直）。</summary>
    CrossLine,
}

/// <summary>
/// 填充样式的纯几何/判定逻辑：只要「填不填、描不描边、平行线落在哪」，
/// 具体绘制（画刷、笔宽、颜色）留在 <c>Hangline</c> UI 层。
/// </summary>
public static class FillStyleGeometry
{
    /// <summary>
    /// <c>gap &lt;= 0</c> 时使用的默认线距（像素），与源码默认一致。
    /// </summary>
    public const double DefaultGap = 8.0;

    /// <summary>
    /// 该样式是否需要实心填充。
    /// 只有 <see cref="FillStyleKind.Solid"/> 为真；其余三种都不填，只画边或线。
    /// </summary>
    /// <param name="kind">填充样式。</param>
    public static bool IsSolid(FillStyleKind kind) => kind == FillStyleKind.Solid;

    /// <summary>
    /// 该样式是否「仅描边」（不填充、不画内部线）。
    /// 只有 <see cref="FillStyleKind.Border"/> 为真；<see cref="FillStyleKind.Line"/> 与
    /// <see cref="FillStyleKind.CrossLine"/> 内部有平行线，不算纯描边。
    /// </summary>
    /// <param name="kind">填充样式。</param>
    public static bool IsStrokeOnly(FillStyleKind kind) => kind == FillStyleKind.Border;

    /// <summary>
    /// 该样式是否需要在矩形内部画平行线。
    /// <see cref="FillStyleKind.Line"/> 与 <see cref="FillStyleKind.CrossLine"/> 为真。
    /// </summary>
    /// <param name="kind">填充样式。</param>
    public static bool NeedsLines(FillStyleKind kind)
        => kind == FillStyleKind.Line || kind == FillStyleKind.CrossLine;

    /// <summary>
    /// 该样式是否是双向交叉线。只有 <see cref="FillStyleKind.CrossLine"/> 为真。
    /// </summary>
    /// <param name="kind">填充样式。</param>
    public static bool IsCrossed(FillStyleKind kind) => kind == FillStyleKind.CrossLine;

    /// <summary>
    /// <see cref="FillStyleKind.Line"/> / <see cref="FillStyleKind.CrossLine"/> 的平行线在矩形内的坐标
    /// （图像像素，等距）。
    ///
    /// 从 <paramref name="gap"/> 起每隔 <paramref name="gap"/> 一条，**不含 0 与最大边界本身**
    /// （0 会与描边重合、max 在矩形外）；最后一条距边界不足一个 gap 时照样保留，
    /// 否则贴边会留一条明显空白带。边长不足一个 gap（或尺寸退化）时返回空。
    ///
    /// <paramref name="horizontal"/> 为 <c>true</c> 时是**水平线**，偏移沿高度方向排；
    /// 为 <c>false</c> 时是垂直线，偏移沿宽度方向排。
    /// </summary>
    /// <param name="width">矩形宽（图像像素）。</param>
    /// <param name="height">矩形高（图像像素）。</param>
    /// <param name="horizontal">true = 水平线（沿线高排布）；false = 垂直线（沿线宽排布）。</param>
    /// <param name="gap">线距；&lt;= 0 或 NaN 时回退到 <see cref="DefaultGap"/>。</param>
    public static IReadOnlyList<double> LineOffsets(
        double width, double height, bool horizontal, double gap)
    {
        // 用 !(gap > 0) 而不是 gap <= 0：NaN 参与比较恒为 false，只有取反才拦得住。
        var step = gap > 0 ? gap : DefaultGap;

        // 宽或高任一维退化（0 / 负数 / NaN）都不是有效矩形，直接不给线。
        // 不能只看参与方向的那一边：宽为负时画出来的「水平线」没有合法左右端点。
        if (!(width > 0) || !(height > 0)) return Array.Empty<double>();

        // 水平线沿高度排、垂直线沿宽度排。
        var length = horizontal ? height : width;

        // 边界容差：等于边界的那一条要剔除（它落在描边上，重复画会加深）。
        // 用相对容差，避免浮点误差让「正好落在边界」的线漏进来。
        var limit = length - 1e-9 * Math.Max(1.0, length);

        var offsets = new List<double>();
        // 逐条按 i * step 计算，不做累加，避免小数 gap 下的浮点漂移。
        for (var i = 1; ; i++)
        {
            var offset = i * step;
            if (offset > limit) break;
            offsets.Add(offset);
        }
        return offsets;
    }

    /// <summary>
    /// 一次算出某个填充样式在给定矩形内需要的全部线。
    ///
    /// <see cref="FillStyleKind.Solid"/> 与 <see cref="FillStyleKind.Border"/> 返回空
    /// （前者靠填充、后者靠描边，都不需要内部线）。
    /// <see cref="FillStyleKind.Line"/> 只给一组水平线；
    /// <see cref="FillStyleKind.CrossLine"/> 给水平 + 垂直两组。
    /// </summary>
    /// <param name="kind">填充样式。</param>
    /// <param name="width">矩形宽。</param>
    /// <param name="height">矩形高。</param>
    /// <param name="gap">线距；&lt;= 0 或 NaN 时回退到 <see cref="DefaultGap"/>。</param>
    public static IReadOnlyList<FillLine> Lines(
        FillStyleKind kind, double width, double height, double gap)
    {
        if (!NeedsLines(kind)) return Array.Empty<FillLine>();

        var result = new List<FillLine>();

        // 水平线：按高度方向排列
        foreach (var y in LineOffsets(width, height, horizontal: true, gap))
        {
            result.Add(new FillLine(FillLineDirection.Horizontal, y));
        }

        // 交叉样式再加一组垂直线：按宽度方向排列
        if (IsCrossed(kind))
        {
            foreach (var x in LineOffsets(width, height, horizontal: false, gap))
            {
                result.Add(new FillLine(FillLineDirection.Vertical, x));
            }
        }

        return result;
    }
}

/// <summary>填充线的方向。</summary>
public enum FillLineDirection
{
    /// <summary>水平线，偏移量是 Y。</summary>
    Horizontal = 0,

    /// <summary>垂直线，偏移量是 X。</summary>
    Vertical = 1,
}

/// <summary>一条填充线：方向 + 相对矩形起始边的偏移量。</summary>
public readonly record struct FillLine(FillLineDirection Direction, double Offset);

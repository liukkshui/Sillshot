namespace Hangline.Core;

/// <summary>
/// 吸附配置（v0.5.0 阶段三，对齐 Snow Shot 的 <c>SnowCanvasSnapConfig</c>）。
///
/// 参数值全部照抄源码默认值，不自行发挥：
/// <c>distance = 8.0</c>、<c>lineColor = #FF6B6B</c>、<c>lineWidth = 1.0</c>、
/// <c>markerSize = 8.0</c>、<c>gapDashLength = 4.0</c>、<c>gapDashGap = 4.0</c>。
/// </summary>
public sealed class SnapConfig
{
    /// <summary>是否启用吸附。源码默认 **关闭**——照抄，避免默认干扰既有拖动手感。</summary>
    public bool Enabled { get; set; }

    /// <summary>是否吸附到点（各标注的边缘与中心）。</summary>
    public bool EnablePointSnaps { get; set; } = true;

    /// <summary>是否吸附间距。</summary>
    public bool EnableGapSnaps { get; set; } = true;

    /// <summary>是否显示参考线。</summary>
    public bool ShowGuides { get; set; } = true;

    /// <summary>是否显示间距数值。</summary>
    public bool ShowGapSize { get; set; }

    /// <summary>吸附触发距离（原图像素）。源码 8.0。</summary>
    public double Distance { get; set; } = 8.0;

    /// <summary>参考线颜色。<c>#FF6B6B</c>（浅红）。</summary>
    public SnapColor LineColor { get; set; } = new(0xFF, 0x6B, 0x6B, 0xFF);

    /// <summary>参考线宽度。源码 1.0。</summary>
    public double LineWidth { get; set; } = 1.0;

    /// <summary>吸附标记尺寸。源码 8.0。</summary>
    public double MarkerSize { get; set; } = 8.0;

    /// <summary>间距虚线的实段长度。源码 4.0。</summary>
    public double GapDashLength { get; set; } = 4.0;

    /// <summary>间距虚线的空段长度。源码 4.0。</summary>
    public double GapDashGap { get; set; } = 4.0;
}

/// <summary>
/// 网格配置（v0.5.0，对齐 Snow Shot 的 <c>SnowCanvasGridConfig</c>）。
/// </summary>
public sealed class GridConfig
{
    /// <summary>是否显示网格。源码默认关闭。</summary>
    public bool Enabled { get; set; }

    /// <summary>网格边长。源码 20.0。</summary>
    public double Size { get; set; } = 20.0;
}

/// <summary>
/// 一个颜色值（RGBA，0~255），纯逻辑层用，避免 Core 引用 WPF 的 <c>Color</c>。
/// </summary>
public readonly record struct SnapColor(byte R, byte G, byte B, byte A);

/// <summary>吸附轴的来源说明（用于画参考线时区分是哪个目标吸上的）。</summary>
public enum SnapAxis
{
    /// <summary>X 轴（垂直线）。</summary>
    Vertical = 0,

    /// <summary>Y 轴（水平线）。</summary>
    Horizontal = 1,
}

/// <summary>一条吸附参考线：轴向 + 位置。</summary>
public readonly record struct SnapGuide(SnapAxis Axis, double Position);

/// <summary>
/// 一次吸附计算的结果。
/// </summary>
/// <param name="Dx">X 方向应施加的位移。</param>
/// <param name="Dy">Y 方向应施加的位移。</param>
/// <param name="Guides">需要画的参考线（没吸上时为空）。</param>
public readonly record struct SnapResult(double Dx, double Dy, IReadOnlyList<SnapGuide> Guides)
{
    /// <summary>是否发生了吸附。</summary>
    public bool Snapped => Guides.Count > 0;
}

/// <summary>
/// 吸附计算（v0.5.0 阶段三，纯逻辑）。
///
/// 只算「拖动的矩形应该被拉到哪里」，以及「要画哪些参考线」。
/// 不负责画、不负责鼠标事件——那些在 UI 层。
/// </summary>
public static class Snapping
{
    /// <summary>
    /// 计算一次拖动的吸附。
    ///
    /// 吸附目标：
    /// - 其它标注的三条竖线（左/中/右）与三条横线（上/中/下）；
    /// - 画布边界（0 与 width/height）；
    /// - 网格线（若启用）。
    ///
    /// 取**最近**的那条：X 与 Y 各自独立求解，互不影响。
    /// 都不在 <see cref="SnapConfig.Distance"/> 内时返回零位移。
    /// </summary>
    /// <param name="dragged">正在拖动的矩形（已应用当前位移后的位置）。</param>
    /// <param name="others">其它标注的矩形（吸附目标）。</param>
    /// <param name="canvasWidth">画布宽（用于边界吸附）。</param>
    /// <param name="canvasHeight">画布高。</param>
    /// <param name="config">吸附配置。</param>
    /// <param name="grid">网格配置；null 表示不吸网格。</param>
    public static SnapResult Compute(
        Box dragged,
        IReadOnlyList<Box> others,
        double canvasWidth,
        double canvasHeight,
        SnapConfig config,
        GridConfig? grid = null)
    {
        if (config is null || !config.Enabled)
        {
            return new SnapResult(0, 0, Array.Empty<SnapGuide>());
        }

        var guides = new List<SnapGuide>();

        var dx = SolveAxis(
            dragged.X, dragged.Width, canvasWidth,
            others, verticalAxis: true, config, grid, guides);

        var dy = SolveAxis(
            dragged.Y, dragged.Height, canvasHeight,
            others, verticalAxis: false, config, grid, guides);

        return new SnapResult(dx, dy, guides);
    }

    /// <summary>
    /// 在某一轴上求解最接近的吸附位移。
    ///
    /// 候选值：拖动框的左/中/右（或上/中/下）各自去对齐目标的对应三条线。
    /// 取绝对距离最小的那个，超过阈值则返回 0。
    /// </summary>
    private static double SolveAxis(
        double position,
        double size,
        double canvasExtent,
        IReadOnlyList<Box> others,
        bool verticalAxis,
        SnapConfig config,
        GridConfig? grid,
        List<SnapGuide> guides)
    {
        // 拖动框在这一轴上的三个锚点：起始边、中线、结束边
        var anchors = new[]
        {
            position,
            position + size / 2,
            position + size,
        };

        // 目标线（同样三个位置）
        var targets = new List<double>();

        if (config.EnablePointSnaps)
        {
            foreach (var other in others)
            {
                var start = verticalAxis ? other.X : other.Y;
                var extent = verticalAxis ? other.Width : other.Height;

                targets.Add(start);
                targets.Add(start + extent / 2);
                targets.Add(start + extent);
            }

            // 画布边界。0 归入「起始边」一类、末端归入「结束边」一类，
            // 这样拖动框的左边缘才会吸到画布左边（而不是吸到画布右边）。
            targets.Add(0);
            targets.Add(canvasExtent / 2);
            targets.Add(canvasExtent);
        }

        if (grid is not null && grid.Enabled && grid.Size > 0)
        {
            var step = grid.Size;
            var limit = canvasExtent;
            for (var v = 0.0; v <= limit + 1e-9; v += step)
            {
                targets.Add(v);
            }
        }

        if (targets.Count == 0) return 0;

        var best = Search(anchors, targets, config.Distance, grid, canvasExtent);

        if (best is null) return 0;

        var (bestDelta, bestPosition) = best.Value;

        if (config.ShowGuides)
        {
            guides.Add(new SnapGuide(
                verticalAxis ? SnapAxis.Vertical : SnapAxis.Horizontal,
                bestPosition));
        }

        return bestDelta;
    }

    /// <summary>
    /// 在给定锚点与目标线之间找最近的一次吸附。
    /// 返回 <c>null</c> 表示没有候选在阈值内。
    ///
    /// **同类对齐**：anchor[0]（起始边）只与目标的起始边比、anchor[1]（中线）只与中线比、
    /// anchor[2]（结束边）只与结束边比。这不是纯粹的笛卡尔积——如果任意组合，
    /// 「我的左边缘」会吸到「它的右边缘」，用户看到的是框中框而没对齐边。
    /// 位移量三者相同（都是「锚点值 − 目标值」的相反数），差别在于画哪条参考线。
    /// </summary>
    private static (double Delta, double Position)? Search(
        double[] anchors,
        List<double> targets,
        double threshold,
        GridConfig? grid,
        double canvasExtent)
    {
        double? bestDistance = null;
        double bestDelta = 0;
        double bestPosition = 0;

        // 目标线按「起始边 / 中线 / 结束边」三类分别收集，才能同类对齐
        var starts = new List<double>();
        var middles = new List<double>();
        var ends = new List<double>();

        for (var i = 0; i + 2 < targets.Count; i += 3)
        {
            starts.Add(targets[i]);
            middles.Add(targets[i + 1]);
            ends.Add(targets[i + 2]);
        }

        var buckets = new[] { starts, middles, ends };

        for (var anchorIndex = 0; anchorIndex < 3; anchorIndex++)
        {
            var anchor = anchors[anchorIndex];
            var candidates = buckets[anchorIndex];

            foreach (var target in candidates)
            {
                var delta = target - anchor;
                var distance = Math.Abs(delta);

                if (distance > threshold) continue;
                if (bestDistance is not null && distance >= bestDistance) continue;

                bestDistance = distance;
                bestDelta = delta;
                bestPosition = target;
            }
        }

        // 网格与画布边界不属于三类中的任何一类：任何锚点都可以吸
        if (grid is not null && grid.Enabled && grid.Size > 0)
        {
            var step = grid.Size;
            for (var v = 0.0; v <= canvasExtent + 1e-9; v += step)
            {
                for (var anchorIndex = 0; anchorIndex < 3; anchorIndex++)
                {
                    var delta = v - anchors[anchorIndex];
                    var distance = Math.Abs(delta);

                    if (distance > threshold) continue;
                    if (bestDistance is not null && distance >= bestDistance) continue;

                    bestDistance = distance;
                    bestDelta = delta;
                    bestPosition = v;
                }
            }
        }

        return bestDistance is null ? null : (bestDelta, bestPosition);
    }

    /// <summary>
    /// 网格吸附（独立入口，用于「只吸网格不吸其它标注」的场景）。
    /// </summary>
    /// <param name="value">原值。</param>
    /// <param name="gridSize">网格边长。</param>
    public static double SnapToGrid(double value, double gridSize)
    {
        if (!(gridSize > 0)) return value;
        return Math.Round(value / gridSize) * gridSize;
    }
}

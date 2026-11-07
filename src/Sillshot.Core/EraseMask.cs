namespace Sillshot.Core;

/// <summary>
/// 一个擦除区域（v0.4.1 Task 6）：矩形，或一串圆（画笔轨迹的每个点 + 半径）。
///
/// 两种形态互斥：矩形擦除只有 <see cref="Rect"/>，画笔擦除只有
/// <see cref="Path"/> + <see cref="Radius"/>。共用本类是为了让
/// <see cref="EraseMask.Filter"/> 不必为两种工具各写一套剔除逻辑。
/// </summary>
public sealed class EraseRegion
{
    /// <summary>矩形区域（画笔擦除时为 null）。</summary>
    public Rect2? Rect { get; }

    /// <summary>画笔轨迹中心点（矩形擦除时为空）。</summary>
    public IReadOnlyList<Vec2> Path { get; }

    /// <summary>画笔半径（矩形擦除时为 0）。</summary>
    public double Radius { get; }

    private EraseRegion(Rect2? rect, IReadOnlyList<Vec2> path, double radius)
    {
        Rect = rect;
        Path = path;
        Radius = radius;
    }

    /// <summary>矩形擦除区域。负尺寸 / NaN 会被夹成"不覆盖任何点"（见 <see cref="EraseMask.Contains"/>）。</summary>
    public static EraseRegion ForRect(double x, double y, double width, double height) =>
        new(new Rect2(x, y, width, height), Array.Empty<Vec2>(), 0.0);

    /// <summary>画笔擦除区域：轨迹 + 笔刷半径。半径负数 / NaN 一律当 0。</summary>
    public static EraseRegion ForPath(IReadOnlyList<Vec2> path, double radius) =>
        new(null, path ?? Array.Empty<Vec2>(), double.IsNaN(radius) ? 0.0 : Math.Max(0.0, radius));
}

/// <summary>
/// 擦除剔除（v0.4.1 Task 6，纯逻辑）。
///
/// 语义：擦除标注自身**不画任何东西**，它只让「被它覆盖的其它标注」从结果里消失，
/// 让底下的原图露出来——不是往像素里涂白色。
///
/// 判定用**标注的 Bounds 中心点**是否落在擦除区域内——不用整框求交：
/// 求交会把「只是边角被压到」的大箭头也擦掉，用户会觉得「我明明只擦那一小块」。
/// 中心点判定与「橡皮压住哪就擦掉哪」的直觉一致。
/// </summary>
public static class EraseMask
{
    /// <summary>
    /// 某个点是否落在擦除区域内。
    ///
    /// - 矩形区域：边界算在区域内（与 <see cref="SpotlightMask.HoleContains"/> 的矩形判定一致）；
    ///   退化矩形（宽或高 ≤ 0 / NaN）不包含任何点。
    /// - 画笔区域：点到**轨迹线段**的距离 ≤ 半径。按线段而不是按孤立点判定，
    ///   否则鼠标采样间隔大时，快速划过的中间一段会漏擦。
    ///   空轨迹不包含任何点。
    ///
    /// 坐标非有限值（NaN / ∞）一律返回 false：宁可擦不掉，也不要算出怪结果。
    /// </summary>
    public static bool Contains(EraseRegion region, double x, double y)
    {
        if (region is null) return false;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return false;

        if (region.Rect is { } r)
        {
            // !(w > 0) 而不是 w <= 0：NaN 参与比较恒为 false，只有取反能拦住它。
            if (!(r.Width > 0) || !(r.Height > 0)) return false;
            return x >= r.X && x <= r.X + r.Width
                && y >= r.Y && y <= r.Y + r.Height;
        }

        var path = region.Path;
        if (path.Count == 0) return false;

        // 单点轨迹没有线段，退化成"点到点"的距离判定。
        if (path.Count == 1)
        {
            return DistanceToSegment(x, y, path[0].X, path[0].Y, path[0].X, path[0].Y)
                <= region.Radius;
        }

        for (var i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            if (DistanceToSegment(x, y, a.X, a.Y, b.X, b.Y) <= region.Radius) return true;
        }
        return false;
    }

    /// <summary>
    /// 从 <paramref name="annotations"/> 里剔除被任一擦除区域覆盖的标注，
    /// 返回应保留的列表（**保持原顺序**）。
    ///
    /// 擦除区域本身也会被剔除：它的 Bounds 中心点自然落在自己的区域内，
    /// 于是「擦除自身不画任何东西」不需要额外特判。两个擦除区域互相覆盖时
    /// 后一个会把前一个剔掉——同样合理（等于擦掉橡皮的痕迹）。
    /// </summary>
    public static IReadOnlyList<T> Filter<T>(
        IReadOnlyList<T> annotations,
        IReadOnlyList<EraseRegion> erasers,
        Func<T, Rect2> boundsOf,
        Func<T, bool>? isUnremovable = null) where T : class
    {
        if (annotations is null || annotations.Count == 0) return Array.Empty<T>();
        // 没有擦除区域时原样返回，避免白跑一遍装箱与列表分配。
        if (erasers is null || erasers.Count == 0) return annotations;

        var kept = new List<T>(annotations.Count);
        foreach (var a in annotations)
        {
            if (a is null) continue;

            // 语义上不可被擦除的标注（如铺满整图的水印）直接保留：
            // 「擦掉一部分水印」没有意义，要么整张有、要么整张没有。
            // 这条保护必须由调用方显式声明，不能依赖「它的 Bounds 恰好极大」的巧合——
            // 那种巧合会在改参数时静默失效（v0.4.1 最终审阅 I-3）。
            if (isUnremovable is not null && isUnremovable(a))
            {
                kept.Add(a);
                continue;
            }

            var b = boundsOf(a);
            var cx = b.X + b.Width / 2;
            var cy = b.Y + b.Height / 2;

            var covered = false;
            foreach (var e in erasers)
            {
                if (Contains(e, cx, cy))
                {
                    covered = true;
                    break;
                }
            }
            if (!covered) kept.Add(a);
        }
        return kept;
    }

    /// <summary>
    /// 点 (px,py) 到线段 (x1,y1)-(x2,y2) 的距离。
    /// 线段退化成一点时就是两点距离，不用特判。
    /// </summary>
    private static double DistanceToSegment(
        double px, double py, double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var lenSq = dx * dx + dy * dy;

        // 退化线段：避免除 0。
        if (lenSq <= 0)
        {
            var ex = px - x1;
            var ey = py - y1;
            return Math.Sqrt(ex * ex + ey * ey);
        }

        // 把点投影到线段上，t 夹到 [0,1] 保证落在**线段**而不是延长线上。
        var t = ((px - x1) * dx + (py - y1) * dy) / lenSq;
        t = Math.Clamp(t, 0.0, 1.0);

        var qx = x1 + dx * t;
        var qy = y1 + dy * t;
        var ddx = px - qx;
        var ddy = py - qy;
        return Math.Sqrt(ddx * ddx + ddy * ddy);
    }
}

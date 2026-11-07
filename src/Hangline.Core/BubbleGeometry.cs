namespace Hangline.Core;

/// <summary>
/// 对话气泡的尾巴几何（v0.4.1 Task 8）。
///
/// 尾巴是一个**三点三角形**：主体底缘左侧点、主体底缘右侧点、尾巴尖。
/// 两个底点贴在椭圆内部（比底缘往上一点），这样多边形与椭圆有交叠、视觉上连成一体，
/// 而不是从边缘外面飘出去——与 <see cref="ShapeGeometry.ThoughtBubble"/> 同样的取舍。
///
/// 纯逻辑：尾巴是否自洽（尖在下方、在主体范围内、三点不共线）可以在 Core 里单测，
/// 不必靠 UI 肉眼检查。
/// </summary>
public static class BubbleGeometry
{
    /// <summary>两个底点距中心的横向偏移，占主体宽度的比例。</summary>
    public const double TailHalfWidthRatio = 0.18;

    /// <summary>底点相对底缘上抬量，占椭圆竖向半径的比例（0.6 = 往上收 60% 半径）。</summary>
    public const double TailBaseInsetRatio = 0.6;

    /// <summary>
    /// 给定椭圆主体的外接矩形与尾巴尖，算出尾巴的三个顶点：
    /// <c>[底缘左点, 底缘右点, 尾巴尖]</c>。
    ///
    /// 退化主体（宽或高为 0 / 负数 / NaN）或尾巴尖含 NaN 时返回空序列，调用方跳过绘制——
    /// 宁可没有尾巴，也不能往 <c>Polygon.Points</c> 塞 NaN（WPF 会丢整条几何）。
    /// </summary>
    public static IReadOnlyList<Vec2> Tail(Box body, Vec2 tip)
    {
        if (!body.HasArea) return Array.Empty<Vec2>();
        if (!double.IsFinite(tip.X) || !double.IsFinite(tip.Y)) return Array.Empty<Vec2>();

        // 椭圆竖向半径；上抬量按它算，这样主体越扁底点越贴近底缘。
        var radiusY = body.Height / 2;
        var baseY = body.Bottom - radiusY * TailBaseInsetRatio;
        var halfWidth = body.Width * TailHalfWidthRatio;

        return new[]
        {
            new Vec2(body.CenterX - halfWidth, baseY),
            new Vec2(body.CenterX + halfWidth, baseY),
            tip,
        };
    }
}

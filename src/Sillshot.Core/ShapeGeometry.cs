namespace Sillshot.Core;

/// <summary>
/// 矩形框（避免 Core 依赖 WPF 的 <c>System.Windows.Rect</c>）。
/// 与 WPF 的 Rect 一样用 (X, Y, Width, Height) 语义。
/// </summary>
public readonly record struct Box(double X, double Y, double Width, double Height)
{
    /// <summary>右边界 = X + Width。</summary>
    public double Right => X + Width;

    /// <summary>下边界 = Y + Height。</summary>
    public double Bottom => Y + Height;

    /// <summary>中心 X。</summary>
    public double CenterX => X + Width / 2;

    /// <summary>中心 Y。</summary>
    public double CenterY => Y + Height / 2;

    /// <summary>是否为有意义的非零面积（负尺寸 / NaN 都不算）。</summary>
    public bool HasArea => Width > 0 && Height > 0;
}

/// <summary>思考气泡：一个主体椭圆 + 一条尾巴的点序列（坐标均为原图像素）。</summary>
public readonly record struct ThoughtBubble(Box Ellipse, IReadOnlyList<Vec2> Tail);

/// <summary>
/// 形状几何（v0.4.1 Task 4）：矩形 / 椭圆 / 菱形 / 思考气泡。
/// 纯逻辑，不引 WPF；编辑器 UI 层拿到顶点后负责绘制。
/// </summary>
public static class ShapeGeometry
{
    /// <summary>
    /// 菱形的四个顶点（按**上 → 右 → 下 → 左**顺序，保证多边形不自交）。
    /// 退化矩形（宽或高为 0 / 负数 / NaN）返回空序列，调用方应跳过绘制。
    /// </summary>
    public static IReadOnlyList<Vec2> Diamond(double x, double y, double w, double h)
    {
        // 用 !(w > 0) 而不是 w <= 0：NaN 参与比较恒为 false，只有取反才拦得住。
        if (!(w > 0) || !(h > 0)) return Array.Empty<Vec2>();

        var cx = x + w / 2;
        var cy = y + h / 2;
        return new[]
        {
            new Vec2(cx, y),          // 上
            new Vec2(x + w, cy),      // 右
            new Vec2(cx, y + h),      // 下
            new Vec2(x, cy),          // 左
        };
    }

    /// <summary>
    /// 椭圆的外接矩形就是给定矩形（语义占位，便于调用方统一处理）。
    /// 负尺寸收成 0：否则画出来的椭圆半径是负数，WPF 会直接抛。
    /// </summary>
    public static Box EllipseBounds(double x, double y, double w, double h) =>
        new(x, y, Math.Max(0, w), Math.Max(0, h));

    /// <summary>
    /// 思考气泡：主体椭圆占上方约 75%，尾巴从底部偏左处往下伸。
    ///
    /// 尾巴首点的 y 取 <c>bodyH - 4</c>（贴在椭圆内部、离底缘 4px），
    /// 这样多边形与椭圆有交叠、视觉上连成一体，而不是从椭圆边缘外面飘出去。
    /// </summary>
    public static ThoughtBubble ThoughtBubble(double x, double y, double w, double h)
    {
        // 高度退化（0 / 负数 / NaN）时主体至少 1px 高，避免画半径为 0 或负的椭圆。
        var bodyH = h > 0 ? Math.Max(1, h * 0.75) : 1;
        var width = Math.Max(0, w);

        var ellipse = new Box(x, y, width, bodyH);

        var tail = new List<Vec2>
        {
            new(x + width * 0.35, y + bodyH - 4),
            new(x + width * 0.18, y + h),
            new(x + width * 0.30, y + bodyH - 6),
        };
        return new ThoughtBubble(ellipse, tail);
    }
}

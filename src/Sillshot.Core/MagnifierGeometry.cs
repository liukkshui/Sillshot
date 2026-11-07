namespace Sillshot.Core;

/// <summary>
/// 放大镜的采样映射（v0.4.1 Task 10）：<see cref="Target"/> 是镜片画在图上的框，
/// <see cref="Source"/> 是从像素里要抠的那块（<see cref="Target"/> 按 <see cref="Factor"/>
/// 缩小、并且与它同心）。<see cref="Factor"/> 为 0 表示**退化映射**，调用方必须跳过。
/// </summary>
public readonly record struct MagnifierMapping(Rect2 Source, Rect2 Target, double Factor)
{
    /// <summary>是否是可画的映射（退化时 false）。</summary>
    public bool HasArea => Factor > 0 && Target.Width > 0 && Target.Height > 0;
}

/// <summary>
/// 整数像素矩形（放大镜抠图用）。
///
/// 不复用 <c>ScreenGeometry.PixelRect</c>：那个是虚拟桌面的 (Left, Top) 语义，
/// 而且带 <c>Contains</c> 这类窗口相关方法；放大镜的 (X, Y, Width, Height) 是
/// 图像内坐标，混用只会让读者猜。
/// </summary>
public readonly record struct SourceRect(int X, int Y, int Width, int Height)
{
    /// <summary>右边界（不含）。</summary>
    public int Right => X + Width;

    /// <summary>下边界（不含）。</summary>
    public int Bottom => Y + Height;
}

/// <summary>
/// 放大镜几何（v0.4.1 Task 10）：纯逻辑，不引 WPF，可单测。
///
/// 这里只回答「抠哪块、画到哪」；真正的像素放大由 UI 层的
/// <c>AnnotationRenderer.Bake</c> 用 <c>CroppedBitmap</c> 做，取源区域一律走
/// <see cref="IntegerSourceRect"/>（保证矩形完全落在图内且宽高 &gt;= 1）。
/// </summary>
public static class MagnifierGeometry
{
    /// <summary>
    /// 倍数下限：小于 1.2 的"放大"肉眼几乎看不出，还会让圆里外的内容错位。
    /// </summary>
    public const double MinFactor = 1.2;

    /// <summary>倍数上限：超过 8 倍只剩马赛克般的色块，没有信息量。</summary>
    public const double MaxFactor = 8.0;

    /// <summary>
    /// 由「圆心 + 半径 + 倍数」推出源/目标矩形。
    ///
    /// 目标 = 以 (cx,cy) 为心、边长 2×radius 的正方形，裁剪到图像内；
    /// 源 = 裁剪后目标的相似形，按 factor 缩小、以**裁剪后目标的中心**为心。
    ///
    /// 退化（图尺寸非法、坐标非有限、半径非正、裁剪后任一边 &lt;= 0）
    /// 返回 <c>Factor == 0</c> 的映射。
    /// </summary>
    public static MagnifierMapping FromCenter(
        double cx, double cy, double radius,
        double factor, int imageWidth, int imageHeight)
    {
        // 图尺寸 / 坐标 / 半径非法一律退化：这些值参与裁剪算式时没法"修好"，
        // 与其猜一个值，不如让调用方明确跳过。
        if (!(imageWidth > 0) || !(imageHeight > 0)) return Degenerate();
        if (!double.IsFinite(cx) || !double.IsFinite(cy)) return Degenerate();
        if (!(radius > 0) || !double.IsFinite(radius)) return Degenerate();

        // NaN 归到下限（让 NaN 一路传进裁剪算式是最坏的选择）；越界由 Clamp 收到边界。
        var f = double.IsNaN(factor) ? MinFactor : Math.Clamp(factor, MinFactor, MaxFactor);

        // 1) 目标：正方形，裁到图像边界。
        var tx0 = Math.Max(0.0, cx - radius);
        var tx1 = Math.Min((double)imageWidth, cx + radius);
        var ty0 = Math.Max(0.0, cy - radius);
        var ty1 = Math.Min((double)imageHeight, cy + radius);
        var tw = tx1 - tx0;
        var th = ty1 - ty0;
        if (!(tw > 0) || !(th > 0)) return Degenerate();

        var target = new Rect2(tx0, ty0, tw, th);

        // 2) 源：以**裁剪后目标的中心**为心、缩小 f 倍。
        //
        //    简报写的是 `sx = cx - sw/2`（用原始圆心）。但目标被裁之后圆心已经不再
        //    是目标中心，继续用 cx 会让源和目标错位——镜片里显示的就不是"这块放大"。
        //    所以这里一律用目标中心，裁剪与放大两个语义才自洽。
        var tcx = tx0 + tw / 2;
        var tcy = ty0 + th / 2;
        var sw = tw / f;
        var sh = th / f;
        if (!(sw > 0) || !(sh > 0)) return Degenerate();

        var sx0 = tcx - sw / 2;
        var sy0 = tcy - sh / 2;

        // 3) 结构性保证 + 浮点兜底：源一定落在目标内（f >= 1.2），这里再夹一次，
        //    免得浮点误差那 1e-16 让下游的 floor/ceil 越界一格。
        var maxSx = Math.Max(0.0, imageWidth - sw);
        var maxSy = Math.Max(0.0, imageHeight - sh);
        sx0 = Math.Clamp(sx0, 0.0, maxSx);
        sy0 = Math.Clamp(sy0, 0.0, maxSy);

        return new MagnifierMapping(
            new Rect2(sx0, sy0, sw, sh),
            target,
            f);
    }

    /// <summary>
    /// 把目标矩形内的点 (tx,ty) 反解成源图坐标（线性映射，目标角对应源角）。
    /// 退化映射原样返回源的左上角，不抛。
    /// </summary>
    public static Vec2 ToSource(MagnifierMapping m, double tx, double ty)
    {
        if (!(m.Target.Width > 0) || !(m.Target.Height > 0))
        {
            return new Vec2(m.Source.X, m.Source.Y);
        }

        var u = (tx - m.Target.X) / m.Target.Width;
        var v = (ty - m.Target.Y) / m.Target.Height;
        return new Vec2(
            m.Source.X + u * m.Source.Width,
            m.Source.Y + v * m.Source.Height);
    }

    /// <summary>
    /// 引线端点：从镜片圆边指向原始位置。返回 <c>[圆边上的起点, 原始位置]</c>。
    ///
    /// 原始位置落在镜片内时返回空（不需要"指出去"）；退化映射同样返回空。
    /// </summary>
    public static IReadOnlyList<Vec2> LeaderLine(
        MagnifierMapping m, double originX, double originY)
    {
        if (!(m.Factor > 0)) return Array.Empty<Vec2>();
        if (!double.IsFinite(originX) || !double.IsFinite(originY)) return Array.Empty<Vec2>();
        if (!(m.Target.Width > 0) || !(m.Target.Height > 0)) return Array.Empty<Vec2>();

        var cx = m.Target.X + m.Target.Width / 2;
        var cy = m.Target.Y + m.Target.Height / 2;

        // 镜片是圆，但目标框可能因为贴边被裁成矩形：取短边一半当半径，
        // 这样引线起点仍在可见的圆上，不会露在裁剪后的框外。
        var r = Math.Min(m.Target.Width, m.Target.Height) / 2;

        var dx = originX - cx;
        var dy = originY - cy;
        var len = Math.Sqrt(dx * dx + dy * dy);

        // len <= r：原始位置在镜片里，引线没有意义（画出来会横穿镜片内容）。
        if (!(len > r) || !double.IsFinite(len)) return Array.Empty<Vec2>();

        var start = new Vec2(cx + dx / len * r, cy + dy / len * r);
        return new[] { start, new Vec2(originX, originY) };
    }

    /// <summary>
    /// 把（可能带小数、可能贴边的）源矩形取成**完全落在图内的整数像素矩形**，
    /// 宽高保证 &gt;= 1。
    ///
    /// 这是本任务唯一的崩溃风险点：<c>CroppedBitmap</c> / <c>CopyPixels</c> 的矩形
    /// 一旦越界或宽高为 0 就直接抛。所有调用方都必须走这个入口拿整数矩形。
    /// </summary>
    public static SourceRect IntegerSourceRect(
        MagnifierMapping m, int imageWidth, int imageHeight)
    {
        if (!(imageWidth > 0) || !(imageHeight > 0)) return new SourceRect(0, 0, 0, 0);
        if (!(m.Source.Width > 0) || !(m.Source.Height > 0)) return new SourceRect(0, 0, 0, 0);

        var x0 = (int)Math.Floor(m.Source.X);
        var y0 = (int)Math.Floor(m.Source.Y);
        var x1 = (int)Math.Ceiling(m.Source.X + m.Source.Width);
        var y1 = (int)Math.Ceiling(m.Source.Y + m.Source.Height);

        // 先夹左上，再夹右下（并保证右下至少比左上大 1 像素）。
        x0 = Math.Clamp(x0, 0, imageWidth - 1);
        y0 = Math.Clamp(y0, 0, imageHeight - 1);
        x1 = Math.Clamp(x1, x0 + 1, imageWidth);
        y1 = Math.Clamp(y1, y0 + 1, imageHeight);

        return new SourceRect(x0, y0, x1 - x0, y1 - y0);
    }

    private static MagnifierMapping Degenerate() =>
        new(new Rect2(0, 0, 0, 0), new Rect2(0, 0, 0, 0), 0.0);
}

namespace Hangline.Core;

/// <summary>
/// 四角独立的圆角半径（v0.5.0 阶段一 Task A）。
///
/// 对齐 Snow Shot 源码的 <c>SnowCanvasCornerRadii{ topLeft, topRight, bottomRight, bottomLeft }</c>。
/// 四个角各自一个半径，顺序与 WPF <c>CornerRadius</c> 的构造顺序一致。源码默认 <c>{ 6, 6, 6, 6 }</c>。
///
/// 纯逻辑类型，不引 <c>System.Windows</c>；编辑器 UI 层拿到四个数值后自己画圆角矩形。
/// 构造时即把负值（含 NaN）归 0，保证「半径永不为负」这个不变量在任何入口都成立。
///
/// **注意**：不要改回 <c>readonly record struct CornerRadii(double tl, double tr, double br, double bl)</c>
/// 这种 positional 写法。positional record 会为每个参数生成一个直接赋值的主构造函数，
/// 自定义构造函数不会被使用，负值归 0 的约束会静默失效（v0.5.0 实测踩过这个坑）。
/// </summary>
public readonly record struct CornerRadii
{
    /// <summary>左上角半径（图像像素）。</summary>
    public double TopLeft { get; }

    /// <summary>右上角半径（图像像素）。</summary>
    public double TopRight { get; }

    /// <summary>右下角半径（图像像素）。</summary>
    public double BottomRight { get; }

    /// <summary>左下角半径（图像像素）。</summary>
    public double BottomLeft { get; }

    /// <summary>
    /// 按 **左上 → 右上 → 右下 → 左下** 的顺序构造。
    /// 负数参数按「负值一律归 0」的规则收成 0。
    /// </summary>
    /// <param name="topLeft">左上角半径。</param>
    /// <param name="topRight">右上角半径。</param>
    /// <param name="bottomRight">右下角半径。</param>
    /// <param name="bottomLeft">左下角半径。</param>
    public CornerRadii(double topLeft, double topRight, double bottomRight, double bottomLeft)
    {
        TopLeft = NonNegative(topLeft);
        TopRight = NonNegative(topRight);
        BottomRight = NonNegative(bottomRight);
        BottomLeft = NonNegative(bottomLeft);
    }

    /// <summary>全零 = 直角矩形（所有圆角都收成 0）。</summary>
    public static CornerRadii Zero { get; } = default;

    /// <summary>源码里矩形/气泡/放大镜的默认圆角：四角都是 6。</summary>
    public static CornerRadii Default { get; } = new(6, 6, 6, 6);

    /// <summary>四角同半径，对应源码的默认 <c>{ 6, 6, 6, 6 }</c>。</summary>
    /// <param name="radius">统一半径；负值按「负值一律归 0」的规则收成 0。</param>
    public static CornerRadii Uniform(double radius)
    {
        var r = NonNegative(radius);
        return new CornerRadii(r, r, r, r);
    }

    /// <summary>
    /// 是否四角全为 0（直角矩形）。
    /// 只有全部为 0 才算——任一角有值就要走圆角绘制，否则会把圆角画丢。
    /// </summary>
    public bool IsZero => TopLeft <= 0 && TopRight <= 0 && BottomRight <= 0 && BottomLeft <= 0;

    /// <summary>
    /// 把每角压到 <c>min(width,height)/2</c> 以内（保证相邻圆角不会互相穿模）。
    ///
    /// 上限取短边的一半：超过这个值时两个角的圆弧会在边中间叠在一起，
    /// 画出来是菱形而不是圆角矩形。宽或高 &lt;= 0（含 NaN）时退化返回 <see cref="Zero"/>。
    /// </summary>
    /// <param name="width">矩形宽（图像像素）。</param>
    /// <param name="height">矩形高（图像像素）。</param>
    public CornerRadii ClampTo(double width, double height)
    {
        // 用 !(x > 0) 而不是 x <= 0：NaN 参与比较恒为 false，只有取反才拦得住。
        if (!(width > 0) || !(height > 0)) return Zero;

        var cap = Math.Min(width, height) / 2;

        // 每个角独立压，不要统一取最小值——那样会把小圆角也放大成上限。
        return new CornerRadii(
            Math.Min(TopLeft, cap),
            Math.Min(TopRight, cap),
            Math.Min(BottomRight, cap),
            Math.Min(BottomLeft, cap));
    }

    /// <summary>
    /// 每角按 <paramref name="s"/> 缩放（导出时按倍率缩放用）。
    /// 缩放后为负值（放大倍率为负）一律归 0，由构造函数统一收口。
    /// </summary>
    /// <param name="s">缩放系数。</param>
    public CornerRadii Scale(double s) => new(
        TopLeft * s,
        TopRight * s,
        BottomRight * s,
        BottomLeft * s);

    /// <summary>负值归 0（NaN 也算无效值），保持半径非负。</summary>
    private static double NonNegative(double value) => value > 0 ? value : 0;
}

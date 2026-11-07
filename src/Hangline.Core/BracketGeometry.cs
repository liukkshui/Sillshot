namespace Hangline.Core;

/// <summary>
/// 一对括号的点序列（v0.4.1 Task 8）。
///
/// 命名说明：一对括号总是「靠小坐标侧的那一个」+「靠大坐标侧的那一个」。
/// - <see cref="Vertical"/>：<see cref="First"/> 是**左**括号、<see cref="Second"/> 是**右**括号；
/// - <see cref="Horizontal"/>：<see cref="First"/> 是**上**括号、<see cref="Second"/> 是**下**括号。
///
/// <see cref="Left"/>/<see cref="Right"/>、<see cref="Top"/>/<see cref="Bottom"/> 是
/// 给调用方按方向取的可读别名，指向的都是同样两条折线。
/// </summary>
public readonly record struct BracketPair(
    IReadOnlyList<Vec2> First,      // 左（竖直版）/ 上（水平版）括号的折线点
    IReadOnlyList<Vec2> Second,     // 右（竖直版）/ 下（水平版）括号的折线点
    double ArmLength)               // 水平（竖直版）/ 竖直（水平版）臂长（像素）
{
    /// <summary>左括号（仅竖直版有意义）。</summary>
    public IReadOnlyList<Vec2> Left => First;

    /// <summary>右括号（仅竖直版有意义）。</summary>
    public IReadOnlyList<Vec2> Right => Second;

    /// <summary>上括号（仅水平版有意义）。</summary>
    public IReadOnlyList<Vec2> Top => First;

    /// <summary>下括号（仅水平版有意义）。</summary>
    public IReadOnlyList<Vec2> Bottom => Second;
}

/// <summary>
/// 括号包注的几何（v0.4.1 Task 8）：把一段内容「括起来」的两条折线。
///
/// 竖直版括住上下方向的内容，在矩形的左右两侧各画一个向内的「⌐」；
/// 水平版括住左右方向的内容，在矩形的上下两侧各画一个向内的「⌐」。
///
/// 纯逻辑，不引 WPF —— UI 层拿到点序列只负责连成折线。
/// </summary>
public static class BracketGeometry
{
    /// <summary>默认臂长占（被括方向）跨度的比例。</summary>
    public const double DefaultArmRatio = 0.15;

    /// <summary>臂长比例的合法下界（再小就看不出来是括号）。</summary>
    public const double MinArmRatio = 0.05;

    /// <summary>臂长比例的合法上界（再大括号就糊成一圈了）。</summary>
    public const double MaxArmRatio = 0.4;

    /// <summary>
    /// 竖直括注（括住上下方向的一段内容）：框的左右两侧各画一个向内的「⌐」。
    ///
    /// 每侧 4 点，例如 <c>Vertical(0, 0, 200, 100, 0.15)</c>（arm = 30）：
    /// 左 <c>(30,0) → (0,0) → (0,100) → (30,100)</c>，
    /// 右 <c>(170,0) → (200,0) → (200,100) → (170,100)</c>。
    /// </summary>
    /// <param name="x"/> 被括住的矩形左上角 X。
    /// <param name="y"/> 被括住的矩形左上角 Y。
    /// <param name="w"/> 矩形宽度（臂长按它算）。
    /// <param name="h"/> 矩形高度。
    /// <param name="armRatio">臂长占宽度的比例，默认 0.15，夹在 0.05~0.4。</param>
    public static BracketPair Vertical(double x, double y, double w, double h,
        double armRatio = DefaultArmRatio)
    {
        // !(w > 0) 而不是 w <= 0：NaN 参与比较恒为 false，只有取反才拦得住。
        if (!(w > 0) || !(h > 0)) return Empty;

        var arm = ArmOf(w, armRatio);
        return new BracketPair(
            new[]
            {
                new Vec2(x + arm, y),      // 从内容侧起笔
                new Vec2(x, y),            // 折到左边缘
                new Vec2(x, y + h),        // 沿边缘往下
                new Vec2(x + arm, y + h),  // 再折回内容侧
            },
            new[]
            {
                new Vec2(x + w - arm, y),
                new Vec2(x + w, y),
                new Vec2(x + w, y + h),
                new Vec2(x + w - arm, y + h),
            },
            arm);
    }

    /// <summary>
    /// 水平括注（括住左右方向的一段内容）：框的上下两侧各画一个向内的「⌐」。
    /// 臂长按**高度**算（与竖直版按宽度算对称）。
    /// </summary>
    /// <param name="x"/> 被括住的矩形左上角 X。
    /// <param name="y"/> 被括住的矩形左上角 Y。
    /// <param name="w"/> 矩形宽度。
    /// <param name="h"/> 矩形高度（臂长按它算）。
    /// <param name="armRatio">臂长占高度的比例，默认 0.15，夹在 0.05~0.4。</param>
    public static BracketPair Horizontal(double x, double y, double w, double h,
        double armRatio = DefaultArmRatio)
    {
        if (!(w > 0) || !(h > 0)) return Empty;

        var arm = ArmOf(h, armRatio);
        return new BracketPair(
            new[]
            {
                new Vec2(x, y + arm),      // 从内容侧起笔
                new Vec2(x, y),            // 折到上边缘
                new Vec2(x + w, y),        // 沿边缘往右
                new Vec2(x + w, y + arm),  // 再折回内容侧
            },
            new[]
            {
                new Vec2(x, y + h - arm),
                new Vec2(x, y + h),
                new Vec2(x + w, y + h),
                new Vec2(x + w, y + h - arm),
            },
            arm);
    }

    /// <summary>
    /// 算臂长：比例先夹到 [0.05, 0.4]，再夹到跨度的一半（否则两条臂会交叉）。
    /// NaN 比例退回默认值，避免把整条折线算成 NaN（WPF 画 NaN 坐标会丢几何）。
    /// </summary>
    private static double ArmOf(double span, double armRatio)
    {
        var ratio = double.IsNaN(armRatio)
            ? DefaultArmRatio
            : Math.Clamp(armRatio, MinArmRatio, MaxArmRatio);
        return Math.Min(span * ratio, span / 2);
    }

    /// <summary>退化输入的返回值：两条都空，不画。</summary>
    private static BracketPair Empty => new(Array.Empty<Vec2>(), Array.Empty<Vec2>(), 0);
}

namespace Hangline.Core;

/// <summary>
/// 聚光灯 / 高亮的遮罩几何（v0.4.1 Task 5）。
///
/// 语义：**选区之外压暗、选区保持明亮**——不是给选区涂一层半透明色，
/// 而是画一个「挖了洞的暗幕」，让原图从洞里真正透出来。
///
/// 这里只放纯逻辑：洞的命中判定与暗度夹取，全部可在 Core 单测。
/// 真正的压暗 + 挖洞由 UI 层的 <c>SpotlightAnnotation</c> 用几何组（EvenOdd）完成。
/// </summary>
public static class SpotlightMask
{
    /// <summary>
    /// 判断点 (px, py) 是否落在要**保持明亮**的洞里。
    ///
    /// - <paramref name="ellipse"/> = false：按矩形判定，边界算在洞内；
    /// - <paramref name="ellipse"/> = true：按矩形的**内接椭圆**判定。
    ///
    /// 退化洞（宽或高 ≤ 0 / NaN）没有任何点属于洞内——此时整张图都被压暗，
    /// 宁可暗一点也不要算出 NaN 让绘制抛异常。
    /// </summary>
    public static bool HoleContains(
        double holeX, double holeY, double holeW, double holeH,
        bool ellipse, double px, double py)
    {
        // !(w > 0) 而不是 w <= 0：NaN 参与比较恒为 false，只有取反能拦住它。
        if (!(holeW > 0) || !(holeH > 0)) return false;
        if (!double.IsFinite(px) || !double.IsFinite(py)) return false;

        if (!ellipse)
        {
            return px >= holeX && px <= holeX + holeW
                && py >= holeY && py <= holeY + holeH;
        }

        // 归一化到单位圆：((px-cx)/(w/2))^2 + ((py-cy)/(h/2))^2 <= 1
        var cx = holeX + holeW / 2;
        var cy = holeY + holeH / 2;
        var nx = (px - cx) / (holeW / 2);
        var ny = (py - cy) / (holeH / 2);
        return nx * nx + ny * ny <= 1.0;
    }

    /// <summary>
    /// 把用户可调的暗度夹到 [0, 1]。
    /// 负数等于「没压暗」、大于 1 会画成纯黑块；NaN 一律当 0（不压暗比瞎压暗安全）。
    /// </summary>
    public static double ClampOpacity(double opacity) =>
        double.IsNaN(opacity) ? 0.0 : Math.Clamp(opacity, 0.0, 1.0);
}

namespace Hangline.Core;

/// <summary>
/// 晾衣绳「弹出停留时间」：设置里按**秒**存（滑块用秒才直观），
/// 引擎（LineWindow 的宽限期计时）按**毫秒**用。
/// 换算与夹紧只在这里定义一份，UI、视图、引擎都从这取，避免三处漂移。
/// </summary>
public static class DwellTime
{
    /// <summary>默认停留 1.5 秒——即 v0.3.x 之前硬编码的 ExpandGraceMs。</summary>
    public const double DefaultSeconds = 1.5;

    /// <summary>滑块可选的下限（秒）。再短就等于没有宽限期，截图会立刻被收走。</summary>
    public const double MinSeconds = 0.5;

    /// <summary>滑块可选的上限（秒）。再长就接近于"永不收起"，失去自动收起的意义。</summary>
    public const double MaxSeconds = 10.0;

    /// <summary>把任意来源（含手改 JSON）的秒数夹到滑块区间。</summary>
    public static double ClampSeconds(double seconds) =>
        Math.Clamp(seconds, MinSeconds, MaxSeconds);

    /// <summary>秒 → 毫秒（夹紧后取整，供 DispatcherTimer/宽限期比较使用）。</summary>
    public static int DwellMs(double seconds) =>
        (int)Math.Round(ClampSeconds(seconds) * 1000);
}

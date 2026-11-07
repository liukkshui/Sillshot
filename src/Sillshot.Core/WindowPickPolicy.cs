namespace Sillshot.Core;

/// <summary>
/// 「光标悬停自动识别窗口」的采纳策略（v0.3.2，纯逻辑，可单测）。
///
/// 光标停在某个窗口上时，覆盖层要决定：这个窗口值不值得自动框选？
/// 太小的（几个像素的工具栏、分隔线）不该采纳，否则用户稍微一动就框到细缝。
/// </summary>
public static class WindowPickPolicy
{
    /// <summary>可采纳的最小窗口边长（物理像素）。比这更小的视为误命中。</summary>
    public const int MinSizePx = 24;

    /// <summary>该窗口矩形是否大到值得自动采纳。</summary>
    public static bool IsAdoptable(int widthPx, int heightPx) =>
        widthPx >= MinSizePx && heightPx >= MinSizePx;

    /// <summary>
    /// 是否应当排除这个窗口（比如本程序自己的窗口——冻结帧里它已经不在画面上了，
    /// 但在探测时刻它可能还在）。
    /// </summary>
    /// <param name="isSameProcess">该窗口是否属于本进程。</param>
    /// <param name="isVisible">该窗口当前是否可见。</param>
    public static bool ShouldExclude(bool isSameProcess, bool isVisible) =>
        isSameProcess || !isVisible;

    /// <summary>
    /// 综合判定：给定候选窗口的尺寸与归属，是否应被采纳为"要截的区域"。
    /// </summary>
    public static bool ShouldAdopt(int widthPx, int heightPx, bool isSameProcess, bool isVisible) =>
        IsAdoptable(widthPx, heightPx) && !ShouldExclude(isSameProcess, isVisible);

    /// <summary>
    /// 把窗口矩形换算成相对冻结帧的物理像素矩形（冻结帧原点可能为负，多屏时）。
    /// 参数用 double 以免 Core 依赖 WPF 的 Rect。
    /// </summary>
    public static (int X, int Y, int Width, int Height) ToFrameLocal(
        int winLeft, int winTop, int winRight, int winBottom,
        int frameOriginX, int frameOriginY)
    {
        var x = winLeft - frameOriginX;
        var y = winTop - frameOriginY;
        return (x, y, Math.Max(0, winRight - winLeft), Math.Max(0, winBottom - winTop));
    }
}

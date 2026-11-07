namespace Sillshot.Core.ScrollCapture;

/// <summary>
/// 长截图的参数表（v0.4.0）。字段与 <c>docs/scroll-capture-spec-prompt.md</c> §12 一一对应。
///
/// 全部是**可调常量**：不同程序（网页 / PDF / 代码编辑器）的滚动粒度差别很大，
/// 出问题时优先调这里，而不是改算法。
/// </summary>
public sealed class ScrollCaptureOptions
{
    // ── 位移识别 ──

    /// <summary>低于这个位移视为「没滚动」，不参与匹配。实际取下限与帧高比例的较大者。</summary>
    public int MinShiftPx = 4;

    /// <summary>最小位移占帧高的比例（与 <see cref="MinShiftPx"/> 取最大）。</summary>
    public double MinShiftRatio = 0.05;

    /// <summary>拼接所需的最小重叠比例：位移不能超过 帧高×(1-这个值)。</summary>
    public double MinOverlapRatio = 0.20;

    /// <summary>单次最大可识别位移（帧高的比例）。</summary>
    public double MaxShiftRatio = 0.80;

    /// <summary>归一化平均差的接受阈值。超过即判定「这帧对不上」。</summary>
    public double ScoreThreshold = 0.012;

    /// <summary>粗搜索的降采样倍率（8×8 块平均）。</summary>
    public int CoarseDownsample = 8;

    /// <summary>精修时在原分辨率上左右搜索的半径（像素）。</summary>
    public int FineSearchRadius = 8;

    // ── 自动滚动的收敛检测 ──

    /// <summary>收敛判定的位移门限（像素）。</summary>
    public int StableEpsilonPx = 1;

    /// <summary>收敛检测的采样间隔（毫秒）。</summary>
    public int StableSampleMs = 16;

    /// <summary>单轮收敛等待上限（毫秒）。</summary>
    public int ConvergeTimeoutMs = 600;

    /// <summary>连续几次「几乎不动」才算滚完。</summary>
    public int StableCountRequired = 2;

    // ── 自动滚动的步长 ──

    /// <summary>初始滚动步长占视口高度的比例（0.70 → 保留 30% 重叠）。</summary>
    public double InitialStepRatio = 0.70;

    /// <summary>自适应步长的目标重叠比例。</summary>
    public double TargetOverlapRatio = 0.30;

    /// <summary>判定「到底」的位移门限（像素）。</summary>
    public int EndOfContentDyPx = 3;

    /// <summary>连续多少轮才判到底。</summary>
    public int EndRoundsRequired = 2;

    /// <summary>自适应步长的修正系数。</summary>
    public double WheelGain = 1.5;

    // ── 画布与节奏 ──

    /// <summary>长图高度上限（会被 <see cref="ScrollGeometry.MaxCanvasHeight"/> 进一步夹紧）。</summary>
    public int MaxCanvasHeight = 16384;

    /// <summary>手动模式抓帧定时器间隔（毫秒）。</summary>
    public int TimerIntervalMs = 20;
}

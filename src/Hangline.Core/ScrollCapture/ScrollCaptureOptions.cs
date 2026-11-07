namespace Hangline.Core.ScrollCapture;

/// <summary>
/// 长截图参数（v0.4.0）。默认值参考 jietuba 的 longstitch 调用参数。
/// </summary>
public sealed class ScrollCaptureOptions
{
    /// <summary>
    /// 最小重叠比例：重叠行数要占较短序列的这个比例才算有效。
    /// jietuba 默认 0.01——很宽松，因为它靠「多候选 + 拒绝缩短」纠错，而不是靠卡阈值。
    /// </summary>
    public double MinOverlapRatio = 0.01;

    /// <summary>
    /// 新帧顶部要跳过的比例（固定标题栏）。
    /// 网页/编辑器常有 sticky header，不跳过会让匹配永远粘在标题栏上。
    /// </summary>
    public double IgnoreTopRatio = 0.12;

    /// <summary>长图高度上限（还会被像素预算进一步夹紧）。</summary>
    public int MaxCanvasHeight = 16384;

    // ── 自动滚动 ──

    /// <summary>
    /// 初始滚动步长占帧高的比例。
    ///
    /// **不要设得太激进**：步长越大，两帧重叠越少，可用的匹配行数就越少。
    /// 帧高 375 时 0.70 会让首轮只重叠 30%，再被 IgnoreTopRatio(12%) 吃掉顶部，
    /// 实际可用重叠只剩 18% —— 记事本这类"每行 22px、窗口只显示 17 行"的场景会直接匹配失败。
    /// 0.40 留出充足重叠，稳得多；跑顺了自适应会把步长自己调大。
    /// </summary>
    public double InitialStepRatio = 0.40;

    /// <summary>
    /// 自适应步长的目标重叠比例。
    /// 取 50% 而不是 30%：留给 IgnoreTopRatio 与行对齐误差足够的余量。
    /// </summary>
    public double TargetOverlapRatio = 0.50;

    /// <summary>
    /// 自适应步长的修正系数。
    /// 取 0.6 而不是 1.5：1.5 会让步长一两轮内就冲到帧高的 85%，
    /// 记事本这类「一屏只有十几行」的窗口会直接滚过头（实测第二轮就到底了）。
    /// 慢一点调整，宁可多滚几轮也不要一次跳过内容。
    /// </summary>
    public double WheelGain = 0.6;

    /// <summary>判定「画面停住」的位移门限（像素）。</summary>
    public int StableEpsilonPx = 2;

    /// <summary>收敛检测采样间隔（毫秒）。</summary>
    public int StableSampleMs = 16;

    /// <summary>单轮收敛等待上限（毫秒）。</summary>
    public int ConvergeTimeoutMs = 700;

    /// <summary>连续几次「几乎不动」才算画面稳定。</summary>
    public int StableCountRequired = 3;

    /// <summary>连续几轮贴在原处不动才判「到底」。</summary>
    public int EndRoundsRequired = 2;

    /// <summary>手动模式的抓帧间隔（毫秒）。</summary>
    public int TimerIntervalMs = 30;
}

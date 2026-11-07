namespace Sillshot.Core.ScrollCapture;

/// <summary>自动滚动一轮之后的处置动作。</summary>
public enum AutoRoundAction
{
    /// <summary>继续滚。</summary>
    Continue,

    /// <summary>滚到内容底部，正常结束。</summary>
    ReachedEnd,

    /// <summary>窗口不响应滚轮，降级回手动（已拼内容保全）。</summary>
    NotScrollable,
}

/// <summary>一轮判定的完整结果：动作 + 供下一轮用的新步长 + 计数状态。</summary>
public readonly record struct AutoRoundResult(
    AutoRoundAction Action,
    int NewStep,
    int EndRounds,
    int NoChangeRounds);

/// <summary>
/// 自动滚动的**判定内核**（v0.4.0）。纯逻辑，可单测，不碰 UI / Win32。
///
/// 它要处理的三种误判（对照规格 §9.4）：
/// - **加载慢**：滚下去后内容还在渲染 → 要求连续若干轮才判到底，不要一次就停。
/// - **惯性滚动**：过渡帧不该进拼接 → 由调用方保证只喂「稳定后的帧」给这里。
/// - **到底回弹**：滚到底后回弹几像素，方向与预期相反且位移很小 → 忽略，不计入到底判据。
/// </summary>
public sealed class AutoScrollPolicy
{
    private readonly ScrollCaptureOptions _options;

    private int _step;
    private int _endRounds;
    private int _noChangeRounds;

    /// <summary>
    /// 是否曾经成功滚动过（至少一轮 dy 明显大于 0）。
    ///
    /// 用它区分两个外观相同的终止条件（这是规格 §9.5 的关键）：
    /// - **曾经滚过**，现在不动了 → 内容到底了 → <see cref="AutoRoundAction.ReachedEnd"/>；
    /// - **从头到尾就没动过** → 这个窗口不响应滚轮 → <see cref="AutoRoundAction.NotScrollable"/>。
    ///
    /// 若不区分，两者都是「连续 N 轮 dy≈0」，无法告诉调用方该「正常收工」还是「降级回手动」。
    /// </summary>
    private bool _everScrolled;

    /// <param name="frameHeight">抓帧区域的高度（像素），用于初始化步长与夹紧范围。</param>
    public AutoScrollPolicy(ScrollCaptureOptions options, int frameHeight)
    {
        _options = options;
        FrameHeight = Math.Max(1, frameHeight);
        _step = Math.Max(4, (int)(FrameHeight * options.InitialStepRatio));
    }

    /// <summary>帧高（像素）。</summary>
    public int FrameHeight { get; }

    /// <summary>当前滚轮步长（像素）。</summary>
    public int Step => _step;

    /// <summary>把当前步长换算成滚轮格数（至少 1 格）。</summary>
    public int Notches
    {
        get
        {
            // 经验值：每格约 3 行，行高约 16px。
            const int LinesPerNotch = 3;
            const int LineHeightPx = 16;
            return Math.Max(1, _step / (LinesPerNotch * LineHeightPx));
        }
    }

    /// <summary>
    /// 喂入一轮的实测位移，返回本轮该做什么、以及下一轮的步长。
    /// </summary>
    /// <param name="dy">
    /// Stitcher 报出的位移：> 0 表示内容向下滚动（正常前进），≈0 表示没动。
    /// </param>
    public AutoRoundResult Advance(int dy)
    {
        var abs = Math.Abs(dy);
        var isEnd = abs <= _options.EndOfContentDyPx;

        // 到底回弹：方向与预期相反、且位移很小 → 当作「没动」，不计入到底判据。
        // （跟手能力是 dy>0 前进；dy<0 意味着往回走，极小量是回弹噪声。）
        if (dy < 0 && abs <= 4) isEnd = true;

        if (isEnd)
        {
            _endRounds++;
            _noChangeRounds++;

            if (_endRounds >= _options.EndRoundsRequired)
            {
                // 曾经滚过 → 到底了；从没滚过 → 这个窗口压根不响应滚轮。
                var action = _everScrolled
                    ? AutoRoundAction.ReachedEnd
                    : AutoRoundAction.NotScrollable;

                return new AutoRoundResult(action, _step, _endRounds, _noChangeRounds);
            }

            return new AutoRoundResult(
                AutoRoundAction.Continue, _step, _endRounds, _noChangeRounds);
        }

        _endRounds = 0;
        _noChangeRounds = 0;
        _everScrolled = true;   // 这一轮确实动了

        // 自适应步长：按实际重叠调整。gap 太大（滚得太少）就加大 step；gap 太小就减小。
        var gap = FrameHeight - abs;
        var target = FrameHeight * _options.TargetOverlapRatio;
        var next = (int)Math.Round(_step + (gap - target) * _options.WheelGain);
        _step = (int)Math.Clamp(next, FrameHeight * 0.25, FrameHeight * 0.85);

        return new AutoRoundResult(
            AutoRoundAction.Continue, _step, _endRounds, _noChangeRounds);
    }
}

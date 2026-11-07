using Sillshot.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 自动滚动的判定内核（v0.4.0）：纯逻辑单测，不碰 UI / 不碰 Win32 / 不注入输入。
///
/// 覆盖规格 §9.4 的三种误判对策与 §9.5 的降级兜底。
/// </summary>
public class AutoScrollPolicyTests
{
    private static AutoScrollPolicy Policy(int frameH = 400, ScrollCaptureOptions? opt = null)
        => new(opt ?? new ScrollCaptureOptions(), frameH);

    [Fact]
    public void InitialStepIsSeventyPercentOfFrame()
    {
        var p = Policy(400);
        Assert.Equal(280, p.Step);   // 400 * 0.70
        Assert.True(p.Notches >= 1);
    }

    [Fact]
    public void NormalScrollContinuesAndResetsCounters()
    {
        var p = Policy(400);
        var r = p.Advance(200);

        Assert.Equal(AutoRoundAction.Continue, r.Action);
        Assert.Equal(0, r.EndRounds);
        Assert.Equal(0, r.NoChangeRounds);
    }

    [Fact]
    public void ReachesEndAfterTwoZeroRoundsOnceItHasScrolled()
    {
        var p = Policy(400);

        // 先正常滚一段，证明这个窗口是可滚的
        var moved = p.Advance(200);
        Assert.Equal(AutoRoundAction.Continue, moved.Action);

        // 第一轮 dy≈0：还不到底，继续等（防「加载慢」误判）
        var r1 = p.Advance(0);
        Assert.Equal(AutoRoundAction.Continue, r1.Action);

        // 第二轮仍然 dy≈0 → 判到底
        var r2 = p.Advance(0);
        Assert.Equal(AutoRoundAction.ReachedEnd, r2.Action);
    }

    [Fact]
    public void NeverScrolledMeansNotScrollable()
    {
        // 从头到尾都没动过 → 这个窗口不响应滚轮，应降级回手动（而非误判为「到底」）。
        var p = Policy(400);

        var r1 = p.Advance(0);
        Assert.Equal(AutoRoundAction.Continue, r1.Action);

        var r2 = p.Advance(0);
        Assert.Equal(AutoRoundAction.NotScrollable, r2.Action);
    }

    [Fact]
    public void SingleZeroRoundDoesNotEnd()
    {
        // 加载慢场景：滚下去后内容还没渲染，画面暂时不动。
        // 只一轮不动就判到底会截断长图，所以必须要求连续多轮。
        var p = Policy(400);
        var r = p.Advance(0);
        Assert.Equal(AutoRoundAction.Continue, r.Action);
    }

    [Fact]
    public void ZeroRoundThenMovementResetsEndCounter()
    {
        // 加载完成后画面又动了：到底计数必须清零，不能累加。
        var p = Policy(400);
        p.Advance(200);   // 先滚一段，证明可滚
        p.Advance(0);
        var moving = p.Advance(180);

        Assert.Equal(0, moving.EndRounds);

        // 再连两次不动才算到底（计数从 0 重新开始）
        p.Advance(0);
        var last = p.Advance(0);
        Assert.Equal(AutoRoundAction.ReachedEnd, last.Action);
    }

    [Fact]
    public void NotScrollableAfterRepeatedNoChange()
    {
        // 规格 §9.5：滚不动的程序要降级回手动，且已拼内容保全（那由调用方保证）。
        var p = Policy(400);

        var r1 = p.Advance(0);
        Assert.Equal(AutoRoundAction.Continue, r1.Action);

        var r2 = p.Advance(0);
        // 与「到底」共用同一计数门槛；调用方据 Action 区分：ReachedEnd 还是 NotScrollable。
        Assert.True(r2.Action == AutoRoundAction.NotScrollable
                    || r2.Action == AutoRoundAction.ReachedEnd);
    }

    [Fact]
    public void ReboundTinyBackwardIsTreatedAsNoChange()
    {
        // 到底回弹：滚到底后回弹几像素，方向相反且位移很小 → 忽略，不计入前进。
        var p = Policy(400);
        var r = p.Advance(-2);

        Assert.Equal(1, r.NoChangeRounds);   // 被当作「没动」
        Assert.NotEqual(AutoRoundAction.ReachedEnd, r.Action);   // 一轮还没到底
    }

    [Fact]
    public void RealBackwardScrollIsNotCountedAsEnd()
    {
        // 用户手动往回滚了一大段（这是真实位移，不是回弹）→ 不该判到底。
        var p = Policy(400);
        var r = p.Advance(-120);

        Assert.Equal(0, r.NoChangeRounds);
        Assert.Equal(AutoRoundAction.Continue, r.Action);
    }

    [Fact]
    public void StepAdaptsUpWhenShiftWasTooSmall()
    {
        // 滚得太少 → gap 太大 → 下一轮步长要加大。
        var p = Policy(400);
        var before = p.Step;

        var r = p.Advance(60);   // gap = 340，目标 120，差很多

        Assert.True(r.NewStep > before, $"{before} -> {r.NewStep}");
    }

    [Fact]
    public void StepAdaptsDownWhenShiftWasTooBig()
    {
        // 滚得太多（重叠不足）→ gap 太小 → 下一轮步长要减小。
        var p = Policy(400);
        var before = p.Step;

        var r = p.Advance(370);   // gap = 30，目标 120

        Assert.True(r.NewStep < before, $"{before} -> {r.NewStep}");
    }

    [Theory]
    [InlineData(350)]   // 极小位移
    [InlineData(5)]     // 几乎没动（但大于 EndOfContentDyPx）
    public void StepAlwaysStaysWithinClampRange(int dy)
    {
        var p = Policy(400);
        var opt = new ScrollCaptureOptions();

        // 连续多轮极端位移，步长必须始终落在 [h*0.25, h*0.85]
        for (var i = 0; i < 20; i++)
        {
            var r = p.Advance(dy);
            Assert.InRange(r.NewStep, (int)(400 * 0.25), (int)(400 * 0.85));
        }
    }

    [Fact]
    public void StepClampRangeUsesFrameHeight()
    {
        var p = Policy(100);
        var lo = (int)(100 * 0.25);
        var hi = (int)(100 * 0.85);

        for (var i = 0; i < 10; i++)
        {
            var r = p.Advance(i % 2 == 0 ? 5 : 95);
            Assert.InRange(r.NewStep, lo, hi);
        }
    }

    [Fact]
    public void NotchesIsAtLeastOne()
    {
        var p = Policy(100);
        Assert.True(p.Notches >= 1);
    }
}

using Hangline.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 审阅轮修复的验收测试（Critical 1：周期/重复行内容不许硬拼；
/// Critical 2：惯性短路不许把「静止」当成「前进」）。
///
/// 这两条守的是同一条底线：**多个位移都说得通时，必须说「说不准」**。
/// 周期内容（等高列表、表格、图标墙、重复代码块）正是这种内容：
/// 真实位移与 dy±period 的位移**误差全为 0**，任何「挑最小误差」的策略都会随机选一个。
/// </summary>
public class PeriodicContentTests
{
    private static byte RowTone(int y)
    {
        unchecked
        {
            var u = (uint)y * 2654435761u;
            u ^= u >> 15;
            u *= 2246822519u;
            u ^= u >> 13;
            return (byte)(u >> 24);
        }
    }

    private static byte PixelTone(int contentRow, int x)
        => (byte)(RowTone(contentRow) ^ (byte)((x * 37 + contentRow * 11) % 251));

    /// <summary>
    /// **周期**帧：行内容只取决于 <c>(startRow + y) % period</c>。
    /// 于是 dy 与 dy±period 的位移在像素上**完全等价**，全部误差为 0。
    /// </summary>
    private static byte[] PeriodicFrame(int w, int h, int startRow, int period)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var contentRow = (startRow + y) % period;
            for (var x = 0; x < w; x++)
            {
                var tone = PixelTone(contentRow, x);
                var i = (y * w + x) * 4;
                b[i] = tone; b[i + 1] = tone; b[i + 2] = tone; b[i + 3] = 255;
            }
        }
        return b;
    }

    /// <summary>非周期帧（每行唯一），用于证明「加严没有把正常场景饿死」。</summary>
    private static byte[] Frame(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var tone = PixelTone(startRow + y, x);
                var i = (y * w + x) * 4;
                b[i] = tone; b[i + 1] = tone; b[i + 2] = tone; b[i + 3] = 255;
            }
        }
        return b;
    }

    /// <summary>
    /// 叠加横向 2px 交替 ±amp 的伪影。周期 2 整除像素抽样步长 16，
    /// 所以每帧的抽样点差恒为 amp —— 主通道的像素校验必然否掉，
    /// 而块均值（4×4 子块、8px 宽）不受影响。用来把「主通道失败」制造出来。
    /// </summary>
    private static byte[] WithArtifact(byte[] f, int w, int h, int amp)
    {
        var b = (byte[])f.Clone();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var d = (x % 2 == 0) ? amp : -amp;
                var i = (y * w + x) * 4;
                var v = (byte)Math.Clamp(b[i] + d, 0, 255);
                b[i] = v; b[i + 1] = v; b[i + 2] = v;
            }
        }
        return b;
    }

    // ───────────────────────── Critical 1 ─────────────────────────

    [Theory]
    [InlineData(45, 60)]
    [InlineData(60, 60)]
    [InlineData(95, 60)]
    [InlineData(45, 100)]
    [InlineData(60, 100)]
    public void PeriodicContentReportsIndeterminate(int period, int shift)
    {
        // 周期内容 + 伪影：真实 dy 说得通，dy±period 也说得通。
        // 估计器必须说「说不准」，绝不能给一个 Motion。
        var w = 1024;
        var h = 400;

        var prev = PeriodicFrame(w, h, 0, period);
        var cur = WithArtifact(PeriodicFrame(w, h, shift, period), w, h, 20);

        var est = TileMotionEstimator.Estimate(prev, cur, w, (int)(w * 0.06), 48, null);

        Assert.Equal(MotionOutcome.Indeterminate, est.Outcome);
        Assert.Equal(0, est.Dy);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(60)]
    [InlineData(95)]
    public void PeriodicContentDoesNotStitchWrongOffset(int period)
    {
        // Stitcher 层的验收：宁可 NoOverlap 并保持高度，也绝不能拼出错误内容。
        var w = 1024;
        var h = 400;

        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(PeriodicFrame(w, h, 0, period));

        var r = st.Append(WithArtifact(PeriodicFrame(w, h, 60, period), w, h, 20));

        // 硬拼的后果就是「ContentHeight 从 400 变成 595」这类错误增长。
        Assert.Equal(h, st.ContentHeight);
        Assert.Equal(MotionOutcome.Indeterminate,
            TileMotionEstimator.Estimate(
                PeriodicFrame(w, h, 0, period),
                WithArtifact(PeriodicFrame(w, h, 60, period), w, h, 20),
                w, (int)(w * 0.06), 48, null).Outcome);
        Assert.NotEqual(StitchStatus.Ok, r.Status);
    }

    [Fact]
    public void NonPeriodicContentStillReportsMotion()
    {
        // 加严不能把正常场景饿死：干净的非周期内容，dy=60 仍必须是 Motion。
        var w = 200;
        var h = 400;

        var est = TileMotionEstimator.Estimate(Frame(w, h, 0), Frame(w, h, 60), w, 12, 48, null);

        Assert.Equal(MotionOutcome.Motion, est.Outcome);
        Assert.Equal(60, est.Dy);
    }

    [Fact]
    public void UnrelatedContentStillReportsIndeterminate()
    {
        // 既有契约不能被新护栏改动。
        var alien = new byte[200 * 400 * 4];
        var rnd = new Random(23);
        for (var i = 0; i < alien.Length; i++) alien[i] = (byte)rnd.Next(256);
        for (var i = 3; i < alien.Length; i += 4) alien[i] = 255;

        var est = TileMotionEstimator.Estimate(Frame(200, 400, 0), alien, 200, 12, 48, null);

        Assert.Equal(MotionOutcome.Indeterminate, est.Outcome);
    }

    // ───────────────────────── Critical 2 ─────────────────────────

    [Fact]
    public void StillFrameOnPeriodicContentDoesNotAdvance()
    {
        // 周期 60 的内容上：上一轮 dy=60，这一轮**画面完全没动**（同一帧字节）。
        // 惯性短路若只看误差，会把「静止」算成「又滚了 60 行」——
        // 因为 Refine(P, P, guess=60) 在周期 60 内容上误差恰好是 0。
        var w = 200;
        var h = 400;

        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(PeriodicFrame(w, h, 0, 60));
        st.Append(PeriodicFrame(w, h, 60, 60));      // 真实前进 60，建立 LastDy
        var tall = st.ContentHeight;
        var offset = st.Offset;

        var still = st.Append(PeriodicFrame(w, h, 60, 60));   // 完全静止

        Assert.Equal(tall, st.ContentHeight);        // 一行都不许长
        Assert.Equal(offset, st.Offset);             // 视图也不许挪
        Assert.True(still.Dy == 0 || still.Status != StitchStatus.Ok,
            $"静止帧被当成前进：status={still.Status} dy={still.Dy}");
    }

    [Fact]
    public void InertialShortCircuitRejectsStillFrameOnPeriodicContent()
    {
        // 这条**直接针对短路本身**（不只是最终 StitchResult）：
        // 构造成「主通道必然失败」的帧对 —— 加上 ±20 伪影，像素校验必然否掉。
        // 于是这一轮要么被短路放行（= bug），要么明确 NoOverlap（= 正确）。
        //
        // 帧对是「同内容、零位移」：如果短路只看误差，周期 60 的内容上
        // Refine(P, P, guess=60) 误差 0，会被当成「又滚了 60 行」硬拼上去。
        var w = 1024;
        var h = 400;

        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        st.Append(Frame(w, h, 60));            // LastDy = 60（主通道 Ok）
        var tall = st.ContentHeight;
        var offset = st.Offset;

        // 现在喂一个「与上一帧完全相同」且带伪影的帧：
        // 一模一样 ⇒ 真实位移 0；带伪影 ⇒ 主通道像素校验必失败。
        // 于是这一轮要么被短路放行（= bug），要么明确 NoOverlap（= 正确）。
        var lastContent = Frame(w, h, 60);
        var stillWithArtifact = WithArtifact(lastContent, w, h, 20);

        var r = st.Append(stillWithArtifact);

        // 绝不能 dy=60 且长高——那就是把静止当成了前进。
        Assert.False(r.Status == StitchStatus.Ok && r.Dy != 0,
            $"静止帧被短路当成前进：status={r.Status} dy={r.Dy}");
        Assert.Equal(tall, st.ContentHeight);
        Assert.Equal(offset, st.Offset);
    }

    [Fact]
    public void InertialPriorRejectsZeroOffsetExplanation()
    {
        // Critical 2 的本质判据：如果「不动」（dy=0）与「按先验动」（dy=LastDy）
        // **都**有极小误差，那就说不准，短路必须放弃、交回主通道。
        var w = 200;
        var h = 400;
        var f = PeriodicFrame(w, h, 60, 60);

        var atZero = AlignmentRefiner.Refine(f, f, w, 12, 0, 1);
        var atPrior = AlignmentRefiner.Refine(f, f, w, 12, 60, 1);

        Assert.True(atZero.Error < 6.0, $"静止自身的误差应当极小，实际 {atZero.Error}");        Assert.True(atPrior.Error < 6.0,
            $"周期内容上「按先验动 60」的误差也极小（{atPrior.Error}）——这正是歧义的证据");
        // 两个解释都成立 ⇒ 不能凭误差大小选一个。
        Assert.NotEqual(atZero.Dy, atPrior.Dy);
    }

    [Fact]
    public void InertialPriorStillHelpsSteadyScroll()
    {
        // 短路的正当用途：稳定连续滚动。每轮 dy 相同，先验命中且结果正确。
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));

        Assert.Equal(30, st.Append(Frame(w, 400, 30)).Dy);
        Assert.Equal(30, st.Append(Frame(w, 400, 60)).Dy);
        // 第三轮起 LastDy=30 已建立稳态，短路应命中且位移精确。
        var r = st.Append(Frame(w, 400, 90));
        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.Equal(30, r.Dy);
        Assert.Equal(400 + 90, st.ContentHeight);
    }
}

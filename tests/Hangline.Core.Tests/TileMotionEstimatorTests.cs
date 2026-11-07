using Hangline.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 块级运动估计器的单测（Task S / Phase B）。
///
/// 这一组测试要守住本次优化**最重要的语义区分**：
/// <see cref="MotionOutcome.Indeterminate"/> 既不是 <see cref="MotionOutcome.NoMotion"/>，
/// 更不是「到底」。把「说不准」误当成「没动」，自动滚动就会提前收工。
/// </summary>
public class TileMotionEstimatorTests
{
    /// <summary>造一帧，带横向结构（与 StitcherTests.Frame 同款，保证行间可区分）。</summary>
    private static byte[] Frame(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var tone = (byte)(RowTone(startRow + y) ^ (byte)((x * 37 + (startRow + y) * 11) % 251));
                var i = (y * w + x) * 4;
                b[i] = tone;
                b[i + 1] = tone;
                b[i + 2] = tone;
                b[i + 3] = 255;
            }
        }
        return b;
    }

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

    private static byte[] Noise(int w, int h, int seed)
    {
        var b = new byte[w * h * 4];
        var rnd = new Random(seed);
        for (var i = 0; i < b.Length; i++) b[i] = (byte)rnd.Next(256);
        for (var i = 3; i < b.Length; i += 4) b[i] = 255;
        return b;
    }

    /// <summary>低纹理帧：竖向只有 3 个灰度档在循环，行与行几乎无差别。</summary>
    private static byte[] LowTexture(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        var levels = new byte[] { 200, 208, 216 };
        for (var y = 0; y < h; y++)
        {
            var tone = levels[(startRow + y) % 3];
            for (var x = 0; x < w; x++)
            {
                // 极小的横向起伏：每列内敛地抖动 ±1 级，纹理弱到接近纯色。
                var t = (byte)Math.Clamp(tone + (x % 3 == 0 ? 1 : 0), 0, 255);
                var i = (y * w + x) * 4;
                b[i] = t;
                b[i + 1] = t;
                b[i + 2] = t;
                b[i + 3] = 255;
            }
        }
        return b;
    }

    [Fact]
    public void FindsKnownVerticalShiftOnTexturedFrames()
    {
        // 真实位移 64 行 = 2 个 32px 块，正好落在块网格上。
        var prev = Frame(200, 400, 0);
        var cur = Frame(200, 400, 64);

        var est = TileMotionEstimator.Estimate(prev, cur, 200, 12, 0, null);

        Assert.Equal(MotionOutcome.Motion, est.Outcome);
        Assert.Equal(64, est.Dy);
        Assert.True(est.Confidence >= 0.65, $"置信度应当过门限，实际 {est.Confidence}");
        Assert.True(est.ReferenceTiles >= 4, $"参考块太少，实际 {est.ReferenceTiles}");
    }

    [Fact]
    public void IdenticalFramesReportNoMotion()
    {
        // 同一帧 → 确实没动，这才是 NoMotion 的正当用法。
        var prev = Frame(200, 400, 0);

        var est = TileMotionEstimator.Estimate(prev, Frame(200, 400, 0), 200, 12, 0, null);

        Assert.Equal(MotionOutcome.NoMotion, est.Outcome);
        Assert.Equal(0, est.Dy);
    }

    [Fact]
    public void UnrelatedFramesReportIndeterminate()
    {
        // **最关键的一条**：内容是彻底换了一页。
        // 既不能说「没动」（那会被自动滚动当成到底），也不能硬给一个位移（那是拼错内容）。
        var prev = Frame(200, 400, 0);
        var alien = Noise(200, 400, 9);

        var est = TileMotionEstimator.Estimate(prev, alien, 200, 12, 0, null);

        Assert.Equal(MotionOutcome.Indeterminate, est.Outcome);
    }

    [Fact]
    public void HugeShiftIsRejected()
    {
        // 位移 300 行 > 0.6 × 400 = 240 → 那不是滚动，是换页，不能采纳成 Motion。
        var prev = Frame(200, 400, 0);
        var cur = Frame(200, 400, 300);

        var est = TileMotionEstimator.Estimate(prev, cur, 200, 12, 0, null);

        Assert.NotEqual(MotionOutcome.Motion, est.Outcome);
    }

    [Fact]
    public void TooFewTilesReportIndeterminate()
    {
        // 32×32 的极小截图，切不出几个块 → 说不准，不能装作知道。
        var prev = Frame(32, 32, 0);
        var cur = Frame(32, 32, 32);

        var est = TileMotionEstimator.Estimate(prev, cur, 32, 0, 0, null);
        Assert.Equal(MotionOutcome.Indeterminate, est.Outcome);

        var tiny = Frame(20, 20, 0);
        var est2 = TileMotionEstimator.Estimate(tiny, Frame(20, 20, 0), 20, 0, 0, null);
        Assert.Equal(MotionOutcome.Indeterminate, est2.Outcome);
    }

    [Fact]
    public void LowTextureFramesStillReachable()
    {
        // 低纹理页面的兜底：要么给出可信 Motion，要么明说 Indeterminate。
        // **绝不能崩，也不能给 NoMotion**（那会被当成到底）。
        var prev = LowTexture(200, 400, 0);
        var cur = LowTexture(200, 400, 64);

        var est = TileMotionEstimator.Estimate(prev, cur, 200, 12, 0, null);

        Assert.True(
            est.Outcome == MotionOutcome.Motion || est.Outcome == MotionOutcome.Indeterminate,
            $"低纹理帧不该给出 {est.Outcome}");
        if (est.Outcome == MotionOutcome.Motion)
        {
            Assert.Equal(64, est.Dy);
        }
    }

    [Fact]
    public void CandidatesAreSortedByScoreDescending()
    {
        var prev = Frame(200, 400, 0);
        var cur = Frame(200, 400, 64);

        var est = TileMotionEstimator.Estimate(prev, cur, 200, 12, 0, null);

        Assert.NotEmpty(est.Candidates);
        for (var i = 1; i < est.Candidates.Count; i++)
        {
            Assert.True(
                est.Candidates[i - 1].Score >= est.Candidates[i].Score,
                $"候选未按分数降序：{est.Candidates[i - 1].Score} < {est.Candidates[i].Score}");
        }

        // 被选中的候选就是第一名。
        Assert.Equal(est.Candidates[0].Dy, est.Dy);
    }

    [Fact]
    public void IgnoresRightScrollbarAndTopRows()
    {
        // 右侧滚动条每帧不同 + 顶部固定标题栏相同 → 仍应找到真实位移。
        var w = 200;
        var bar = (int)(w * 0.06);

        byte[] WithBar(int startRow, int tone, int headerRows)
        {
            var f = Frame(w, 400, startRow);
            for (var y = 0; y < 400; y++)
            {
                if (y < headerRows)
                {
                    // 固定标题栏：两帧完全相同，不去排除就会把位移吸成 0。
                    for (var x = 0; x < w; x++)
                    {
                        var i = (y * w + x) * 4;
                        f[i] = 30;
                        f[i + 1] = 30;
                        f[i + 2] = 30;
                    }
                    continue;
                }
                for (var x = w - bar; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    f[i] = (byte)tone;
                    f[i + 1] = (byte)tone;
                    f[i + 2] = (byte)tone;
                }
            }
            return f;
        }

        var prev = WithBar(0, 10, 48);
        var cur = WithBar(64, 240, 48);

        var est = TileMotionEstimator.Estimate(prev, cur, w, bar, 48, null);

        Assert.Equal(MotionOutcome.Motion, est.Outcome);
    }

    [Fact]
    public void ReturnsIndeterminateForEmptyOrTooSmallBuffers()
    {
        // 空缓冲/非整行缓冲不能抛异常——调用方（Stitcher 兜底路径）只在正常帧上跑，
        // 但防御性行为要钉住，免得以后有人把它挪到更早的位置。
        var est = TileMotionEstimator.Estimate(
            ReadOnlySpan<byte>.Empty, ReadOnlySpan<byte>.Empty, 200, 0, 0, null);
        Assert.Equal(MotionOutcome.Indeterminate, est.Outcome);

        var f = Frame(200, 400, 0);
        var est2 = TileMotionEstimator.Estimate(f, f, 200, 0, 0, new TileMotionOptions { TileSize = 0 });
        Assert.Equal(MotionOutcome.Indeterminate, est2.Outcome);
    }
}

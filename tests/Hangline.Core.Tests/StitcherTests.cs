using Hangline.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 拼接核心（<see cref="Stitcher"/>）的纯算法单测：全部用合成 BGRA 字节数组，不碰屏幕、不碰 Win32。
/// </summary>
public class StitcherTests
{
    /// <summary>造一张 W x H 的 BGRA 图，每行一个确定的灰度值，便于精确验证位移。</summary>
    private static byte[] Frame(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var v = (byte)((startRow + y) % 251);   // 251 质数，避免周期性混淆
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                b[i] = v; b[i + 1] = v; b[i + 2] = v; b[i + 3] = 255;
            }
        }
        return b;
    }

    /// <summary>
    /// 行纹理不重复的帧：灰度是行号的哈希，任意两行的值都不相干。
    /// <see cref="Frame"/> 用的是模 251 的周期纹理，位移越过 251 行就会产生别名
    /// （250 行位移和 0 行位移画面完全相同），这类帧只能验周期场景本身；
    /// 验「精确位移」「低于 minShift」「大位移」必须用不带周期的纹理。
    /// </summary>
    private static byte[] TallFrame(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var v = RowTone(startRow + y);
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                b[i] = v; b[i + 1] = v; b[i + 2] = v; b[i + 3] = 255;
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

    /// <summary>
    /// 只有中间 80% 列在滚动的帧：左右各 10% 列是与滚动无关的固定纹理
    /// （模拟滚动条、固定侧边栏、浮动按钮）。用它验证「只用中间 80% 列匹配」。
    /// </summary>
    private static byte[] FrameWithStaticEdges(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            var v = RowTone(startRow + y);
            for (var x = 0; x < w; x++)
            {
                // 两边各 10% 列固定不动，中间 80% 列随 startRow 滚动
                var edge = x < (int)(w * 0.1) || x >= w - (int)(w * 0.1);
                var tone = edge ? (byte)((y * 37 + x * 11) % 251) : v;
                var i = (y * w + x) * 4;
                b[i] = tone; b[i + 1] = tone; b[i + 2] = tone; b[i + 3] = 255;
            }
        }
        return b;
    }

    private static byte[] Noise(int w, int h, int seed)
    {
        var b = new byte[w * h * 4];
        var rnd = new Random(seed);
        for (var i = 0; i < b.Length; i++) b[i] = (byte)rnd.Next(256);
        return b;
    }

    // ───────────── 基础位移 ─────────────

    [Theory]
    [InlineData(40)]
    [InlineData(120)]
    public void DetectsKnownShift(int dy)
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        Assert.Equal(StitchStatus.FirstFrame, st.Append(Frame(w, h, 0)).Status);
        var r = st.Append(Frame(w, h, dy));
        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.InRange(r.Dy, dy - 1, dy + 1);
    }

    [Fact]
    public void FirstFrameEstablishesContentHeight()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        Assert.Equal(0, st.ContentHeight);
        Assert.Throws<InvalidOperationException>(() => st.ToBitmap());

        var r = st.Append(TallFrame(w, h, 0));

        Assert.Equal(StitchStatus.FirstFrame, r.Status);
        Assert.Equal(0, r.Dy);
        Assert.Equal(0.0, r.Score);
        Assert.Equal(h, r.ContentHeight);
        Assert.Equal(h, st.ContentHeight);
        Assert.Equal(0, st.Offset);   // 首帧视图顶端就是 canvas 顶端
    }

    [Fact]
    public void OkResultCarriesAppliedShiftAndContentHeight()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));

        var r = st.Append(TallFrame(w, h, 150));

        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.InRange(r.Dy, 149, 151);
        Assert.Equal(st.ContentHeight, r.ContentHeight);
        Assert.Equal(400 + r.Dy, r.ContentHeight);   // 只贴新增的 dy 行
        Assert.Equal(150, st.Offset);
        Assert.True(r.Score <= 0.012);
    }

    [Theory]
    [InlineData(248)]
    [InlineData(312)]
    public void DetectsLargeShiftWithinMaxShift(int dy)
    {
        // maxShift = H - 0.2H = 320，248/312 都在可识别范围内（且都是 8 的倍数，粗搜索块对齐）
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));

        var r = st.Append(TallFrame(w, h, dy));

        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.InRange(r.Dy, dy - 1, dy + 1);
    }

    [Fact]
    public void DetectsBackwardShift()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        st.Append(TallFrame(w, h, 150));

        var back = st.Append(TallFrame(w, h, -100));   // 往回滚 250 行

        Assert.Equal(StitchStatus.Ok, back.Status);
        Assert.InRange(back.Dy, -251, -249);
        Assert.Equal(0, st.Offset);      // 夹在 0 上，不会变负
        Assert.Equal(550, st.ContentHeight);
    }

    // ───────────── 铁律 1：minShift 生效，dy≈0 返回 NoShift ─────────────

    [Fact]
    public void ZeroShiftIsNotAccepted()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        var r = st.Append(Frame(w, h, 0));
        // dy=0 时两帧完全相同，score 恒为 0；minShift 必须把它排除，不能当最优解。
        Assert.Equal(StitchStatus.NoShift, r.Status);
    }

    [Fact]
    public void ZeroShiftDoesNotTouchTheCanvas()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        var before = ReadPixels(st);

        var r = st.Append(TallFrame(w, h, 0));

        Assert.Equal(StitchStatus.NoShift, r.Status);
        Assert.Equal(0, r.Dy);
        Assert.Equal(400, st.ContentHeight);
        Assert.Equal(0, st.Offset);
        Assert.Equal(before, ReadPixels(st));
    }

    [Fact]
    public void BelowMinShiftIsNoShiftNotFailure()
    {
        // minShift = max(4, 400*0.05) = 20，10 行的小抖动达不到 minShift：
        // 这是「没滚」的状态，不是「对不上」的失败。
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        var before = ReadPixels(st);

        var r = st.Append(TallFrame(w, h, 10));

        Assert.Equal(StitchStatus.NoShift, r.Status);
        Assert.Equal(400, st.ContentHeight);
        Assert.Equal(0, st.Offset);
        Assert.Equal(before, ReadPixels(st));
    }

    [Fact]
    public void NoShiftDoesNotReportAFabricatedDy()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));

        var r = st.Append(TallFrame(w, h, 3));

        Assert.Equal(StitchStatus.NoShift, r.Status);
        Assert.InRange(Math.Abs(r.Dy), 0, 20);           // 只允许报 minShift 以内的实测抖动
        Assert.True(r.Score <= 0.012);                    // 抖动是真实的匹配，分数必须很低
    }

    // ───────────── 铁律 2：回滚不缩短 ─────────────

    [Fact]
    public void ScrollBackDoesNotShrinkContent()
    {
        // 用非周期纹理：Frame() 的模 251 周期会让「往回滚」也匹配到同样完美的解，
        // 位移方向不确定，测不出「回滚不缩短」这条铁律。
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        st.Append(TallFrame(w, h, 100));
        var tall = st.ContentHeight;
        var back = st.Append(TallFrame(w, h, 0));   // 往回滚
        Assert.Equal(tall, st.ContentHeight);        // 已拼内容绝不缩短
        Assert.NotEqual(StitchStatus.Failed, back.Status);
    }

    [Fact]
    public void RollbackThenForwardDoesNotDuplicateContent()
    {
        // jietuba 的关键场景：拼到一半回滚检查，再滚回去，高度不能重复增长
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        st.Append(TallFrame(w, h, 100));             // 高度 500，offset 100
        Assert.Equal(500, st.ContentHeight);

        var back = st.Append(TallFrame(w, h, 0));    // 回滚到顶
        Assert.Equal(StitchStatus.Ok, back.Status);
        Assert.Equal(0, st.Offset);
        Assert.Equal(500, st.ContentHeight);

        var again = st.Append(TallFrame(w, h, 100)); // 再滚回来
        Assert.Equal(StitchStatus.Ok, again.Status);
        Assert.Equal(100, st.Offset);
        Assert.Equal(500, st.ContentHeight);         // 仍是 500，不重复拼接
    }

    [Fact]
    public void CanvasContentSurvivesRollback()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        st.Append(TallFrame(w, h, 200));
        var before = ReadPixels(st);

        st.Append(TallFrame(w, h, 50));              // 往回滚 150 行

        Assert.Equal(before, ReadPixels(st));        // 回滚连一个像素都不许改
        Assert.Equal(600, st.ContentHeight);
    }

    // ───────────── 铁律 3：匹配失败不贴帧 ─────────────

    [Fact]
    public void MismatchedFrameReturnsFailed()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));

        var noise = new byte[w * h * 4];
        var rnd = new Random(1);
        for (var i = 0; i < noise.Length; i++) noise[i] = (byte)rnd.Next(256);

        var r = st.Append(noise);
        Assert.Equal(StitchStatus.Failed, r.Status);
    }

    [Fact]
    public void FailedFrameIsNotStitched()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        var before = ReadPixels(st);

        var r = st.Append(Noise(w, h, 7));

        Assert.Equal(StitchStatus.Failed, r.Status);
        Assert.True(r.Score > 0.012);                 // 失败结果要带上真实 score，供日志排查
        Assert.Equal(400, st.ContentHeight);
        Assert.Equal(400, r.ContentHeight);
        Assert.Equal(before, ReadPixels(st));          // canvas 一个像素都没动
    }

    [Fact]
    public void FailureKeepsMatchingAgainstLastGoodFrame()
    {
        // 失败只丢这一帧：下一帧仍然要和「上一帧好的」对齐，而不是和失败帧
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));

        Assert.Equal(StitchStatus.Failed, st.Append(Noise(w, h, 9)).Status);

        var ok = st.Append(TallFrame(w, h, 200));
        Assert.Equal(StitchStatus.Ok, ok.Status);
        Assert.InRange(ok.Dy, 199, 201);
        Assert.Equal(600, st.ContentHeight);
    }

    // ───────────── 中间 80% 列 ─────────────

    [Fact]
    public void FixedSideColumnsDoNotPolluteTheMatch()
    {
        // 左右各 10% 列不动（滚动条/侧边栏），中间 80% 列滚动 60 行。
        // 若把边缘列算进匹配，d=0 会把边缘凑成满分、真正的位移反而分数更高。
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(FrameWithStaticEdges(w, h, 0));

        var r = st.Append(FrameWithStaticEdges(w, h, 60));

        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.InRange(r.Dy, 59, 61);
    }

    // ───────────── 上限保护 ─────────────

    [Fact]
    public void StopsAtMaxHeight()
    {
        var opts = new ScrollCaptureOptions { MaxCanvasHeight = 300 };
        var w = 200; var h = 400;
        var st = new Stitcher(w, opts);
        st.Append(Frame(w, h, 0));
        var r = st.Append(Frame(w, h, 100));
        Assert.Equal(StitchStatus.HeightLimit, r.Status);
    }

    [Fact]
    public void HeightLimitDoesNotStitch()
    {
        var opts = new ScrollCaptureOptions { MaxCanvasHeight = 300 };
        var w = 200; var h = 400;
        var st = new Stitcher(w, opts);
        st.Append(Frame(w, h, 0));
        var before = ReadPixels(st);

        var r = st.Append(Frame(w, h, 100));

        Assert.Equal(StitchStatus.HeightLimit, r.Status);
        Assert.Equal(400, st.ContentHeight);       // 首帧已 400 行（单帧本身就超限，允许保留）
        Assert.Equal(400, r.ContentHeight);
        Assert.Equal(before, ReadPixels(st));
    }

    [Fact]
    public void MaxCanvasHeightIsClampedByPixelBudget()
    {
        // §8.5：上限 = min(MaxCanvasHeight, 100_000_000 / W)
        Assert.Equal(16384, new Stitcher(200, new ScrollCaptureOptions()).MaxCanvasHeight);
        Assert.Equal(12500, new Stitcher(8000, new ScrollCaptureOptions()).MaxCanvasHeight);
        Assert.Equal(300, new Stitcher(200, new ScrollCaptureOptions { MaxCanvasHeight = 300 }).MaxCanvasHeight);
    }

    // ───────────── 生成图像 ─────────────

    [Fact]
    public void ToBitmapMatchesContentHeight()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        st.Append(Frame(w, h, 100));

        var bmp = st.ToBitmap();
        Assert.True(bmp.IsFrozen);
        Assert.Equal(w, bmp.PixelWidth);
        Assert.Equal(st.ContentHeight, bmp.PixelHeight);
    }

    [Fact]
    public void ToBitmapContainsExactPixels()
    {
        // 必须用**非周期**纹理：Frame() 是模 251 的周期纹理，dy=100 与 dy=-151 的画面
        // 完全相同，会产出多个同样完美的解，无法验证「贴的是正确的那一段」。
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(TallFrame(w, h, 0));
        st.Append(TallFrame(w, h, 100));

        var px = ReadPixels(st);
        Assert.Equal(500, st.ContentHeight);

        foreach (var y in new[] { 0, 99, 100, 399, 400, 450, 499 })
        {
            var expected = RowTone(y);
            Assert.Equal(expected, px[(y * w) * 4]);
            Assert.Equal(expected, px[(y * w + w / 2) * 4]);
            Assert.Equal(expected, px[(y * w + w - 1) * 4]);
        }
    }

    // ───────────── 入参校验 ─────────────

    [Fact]
    public void RejectsBadFramesAndArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Stitcher(0, new ScrollCaptureOptions()));

        var st = new Stitcher(200, new ScrollCaptureOptions());
        // 长度不是 W*4 的整数倍 → 根本不是一张整宽帧
        Assert.Throws<ArgumentException>(() => st.Append(new byte[200 * 400 * 4 - 4]));
        Assert.Throws<ArgumentException>(() => st.Append(ReadOnlySpan<byte>.Empty));

        st.Append(TallFrame(200, 400, 0));
        // 首帧定下 H 之后，高度变化的帧一律拒绝（canvas 无法容纳另一种行距）
        Assert.Throws<ArgumentException>(() => st.Append(TallFrame(200, 300, 0)));
    }

    /// <summary>把 canvas 读回成 BGRA 字节，用于断言「没有贴帧」时像素完全不变。</summary>
    private static byte[] ReadPixels(Stitcher st)
    {
        var bmp = st.ToBitmap();
        var w = bmp.PixelWidth;
        var h = bmp.PixelHeight;
        var px = new byte[w * h * 4];
        bmp.CopyPixels(px, w * 4, 0);
        return px;
    }
}

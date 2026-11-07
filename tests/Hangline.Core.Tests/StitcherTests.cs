using Hangline.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 拼接器的单测（v0.4.0，算法照 jietuba）。全部用合成帧，不碰屏幕。
/// </summary>
public class StitcherTests
{
    /// <summary>
    /// 造一帧 W×H，每行一个**不重复**的灰度（行号哈希，避免周期混淆）。
    /// <paramref name="startRow"/> 表示这个视口看到的是完整内容的第几行开始。
    /// </summary>
    private static byte[] Frame(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            // 每行都要有**横向结构**（像真实文字行那样有明暗起伏）。
            // 只用单一灰度会让分段哈希和像素校验双双退化成「整行均值」，
            // 测不出真实的匹配行为（真实界面每行都有字形，绝非纯色）。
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

    /// <summary>某一行、第 x 列像素应有的灰度（画面内容的确定性函数）。</summary>
    private static byte PixelTone(int contentRow, int x)
        => (byte)(RowTone(contentRow) ^ (byte)((x * 37 + contentRow * 11) % 251));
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

    [Fact]
    public void FirstFrameSetsContentHeight()
    {
        var st = new Stitcher(200, new ScrollCaptureOptions());
        var r = st.Append(Frame(200, 400, 0));

        Assert.Equal(StitchStatus.FirstFrame, r.Status);
        Assert.Equal(0, r.Dy);
        Assert.Equal(400, r.ContentHeight);
        Assert.Equal(400, st.ContentHeight);
        Assert.Equal(0, st.Offset);
    }

    [Theory]
    [InlineData(40)]
    [InlineData(120)]
    [InlineData(200)]
    public void StitchesForwardScroll(int shift)
    {
        // 视口 400 行，向下滚 shift 行 → 重叠 400-shift 行
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));

        var r = st.Append(Frame(w, 400, shift));

        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.Equal(shift, r.Dy);
        Assert.Equal(400 + shift, st.ContentHeight);
        Assert.Equal(shift, st.Offset);
    }

    [Fact]
    public void StitchedContentHasNoDuplicatedRows()
    {
        // 拼出来的每一行都该是不同的内容行；若拼接位置错，会出现重复行。
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));
        st.Append(Frame(w, 400, 100));

        var bmp = st.ToBitmap();
        var px = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
        bmp.CopyPixels(px, bmp.PixelWidth * 4, 0);

        for (var y = 0; y < 500; y++)
        {
            Assert.Equal(PixelTone(y, 0), px[(y * w) * 4]);
            Assert.Equal(PixelTone(y, w / 2), px[(y * w + w / 2) * 4]);
        }
    }

    [Fact]
    public void NoOverlapWhenContentIsUnrelated()
    {
        var st = new Stitcher(200, new ScrollCaptureOptions());
        st.Append(Frame(200, 400, 0));

        // 完全不同内容的帧：行哈希全不匹配
        var alien = new byte[200 * 400 * 4];
        var rnd = new Random(3);
        for (var i = 0; i < alien.Length; i++) alien[i] = (byte)rnd.Next(256);

        var r = st.Append(alien);
        Assert.Equal(StitchStatus.NoOverlap, r.Status);
        Assert.Equal(400, st.ContentHeight);
    }

    [Fact]
    public void ScrollBackDoesNotShrinkContent()
    {
        // jietuba 的关键约定：往回滚只重新定位视图，已拼内容绝不缩短。
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));
        st.Append(Frame(w, 400, 200));
        Assert.Equal(600, st.ContentHeight);

        var back = st.Append(Frame(w, 400, 100));

        Assert.Equal(StitchStatus.Ok, back.Status);
        Assert.Equal(600, st.ContentHeight);
        Assert.Equal(100, st.Offset);
    }

    [Fact]
    public void RollbackThenForwardDoesNotRegrow()
    {
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));
        st.Append(Frame(w, 400, 200));
        var tall = st.ContentHeight;

        st.Append(Frame(w, 400, 0));
        Assert.Equal(tall, st.ContentHeight);

        st.Append(Frame(w, 400, 200));
        Assert.Equal(tall, st.ContentHeight);
    }

    [Fact]
    public void MaxCanvasHeightIsClampedByPixelBudget()
    {
        Assert.Equal(16384, new Stitcher(200, new ScrollCaptureOptions()).MaxCanvasHeight);
        Assert.Equal(12500, new Stitcher(8000, new ScrollCaptureOptions()).MaxCanvasHeight);
    }

    [Fact]
    public void ToBitmapMatchesContent()
    {
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));
        st.Append(Frame(w, 400, 100));

        var bmp = st.ToBitmap();
        Assert.True(bmp.IsFrozen);
        Assert.Equal(w, bmp.PixelWidth);
        Assert.Equal(500, bmp.PixelHeight);
    }

    [Fact]
    public void ToBitmapThrowsBeforeAnyFrame()
    {
        var st = new Stitcher(200, new ScrollCaptureOptions());
        Assert.Throws<InvalidOperationException>(() => st.ToBitmap());
    }

    [Fact]
    public void RejectsBadArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Stitcher(0, new ScrollCaptureOptions()));

        var st = new Stitcher(200, new ScrollCaptureOptions());
        Assert.Throws<ArgumentException>(() => st.Append(ReadOnlySpan<byte>.Empty));
        Assert.Throws<ArgumentException>(() => st.Append(new byte[200 * 400 * 4 - 4]));

        st.Append(Frame(200, 400, 0));
        Assert.Throws<ArgumentException>(() => st.Append(Frame(200, 300, 0)));
    }

    [Fact]
    public void IgnoresChangingRightEdge()
    {
        // 右侧 6% 是滚动条，每帧都在变。忽略它应仍能正常拼接。
        var w = 200;
        var scrollbarWidth = (int)(w * 0.06);

        byte[] FrameWithScrollbar(int startRow, int bar)
        {
            var f = Frame(w, 400, startRow);
            for (var y = 0; y < 400; y++)
            {
                for (var x = w - scrollbarWidth; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    f[i] = (byte)bar;
                    f[i + 1] = (byte)bar;
                    f[i + 2] = (byte)bar;
                }
            }
            return f;
        }

        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(FrameWithScrollbar(0, 10));
        var r = st.Append(FrameWithScrollbar(100, 200));

        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.Equal(100, r.Dy);
    }
}

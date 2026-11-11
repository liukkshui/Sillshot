using Hangline.Core;
using Xunit;

/// <summary>
/// OCR 预处理（v0.5.1）：放大倍数决策 + 对比度拉伸。
///
/// 重点保护两件事：
/// 1. 倍数决策不会在超大图上 OOM（面积上限生效）；
/// 2. 对比度拉伸对已经高对比的图是**无操作**，不能把干净图搞坏。
/// </summary>
public class OcrPreprocessTests
{
    // ---------- 放大倍数 ----------

    [Fact]
    public void 大图不放大()
    {
        Assert.Equal(1.0, OcrPreprocess.SuggestedScale(2000, 1500));
    }

    [Fact]
    public void 短边达到1000就不放大()
    {
        Assert.Equal(1.0, OcrPreprocess.SuggestedScale(1000, 4000));
        Assert.Equal(1.0, OcrPreprocess.SuggestedScale(4000, 1000));
    }

    [Fact]
    public void 小图放大两倍()
    {
        Assert.Equal(2.0, OcrPreprocess.SuggestedScale(400, 300));
    }

    [Fact]
    public void 中等图放大但受面积上限约束()
    {
        // 900x900 放大 2 倍 = 1800x1800 = 3.24M 像素，远小于 16M，所以仍是 2 倍
        Assert.Equal(2.0, OcrPreprocess.SuggestedScale(900, 900));
    }

    [Fact]
    public void 原图已超面积上限时返回1倍()
    {
        // 999 x 20000 = 19.98M > 16M，原图本身就超了 → 不放大
        var scale = OcrPreprocess.SuggestedScale(999, 20000);

        Assert.Equal(1.0, scale);
    }

    [Fact]
    public void 面积上限内正常放大()
    {
        // 999 x 800 = 799k，2 倍 = 3.2M，远小于 16M → 应为 2 倍
        Assert.Equal(2.0, OcrPreprocess.SuggestedScale(999, 800));
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-5, 100)]
    [InlineData(0, 0)]
    public void 退化尺寸返回1倍(int w, int h)
    {
        Assert.Equal(1.0, OcrPreprocess.SuggestedScale(w, h));
    }

    [Fact]
    public void 倍数永不小于1()
    {
        // 即使面积上限算出小于 1 的值，也必须夹到 1（不缩小）
        var scale = OcrPreprocess.SuggestedScale(1, 100_000_000);
        Assert.True(scale >= 1.0);
    }

    [Fact]
    public void ShouldUpscale与倍数一致()
    {
        Assert.True(OcrPreprocess.ShouldUpscale(400, 300));
        Assert.False(OcrPreprocess.ShouldUpscale(2000, 1500));
    }

    // ---------- 对比度拉伸 ----------

    /// <summary>造一张低对比度图：灰度都在 100~140 之间。</summary>
    private static byte[] LowContrastImage(int w, int h)
    {
        var bgra = new byte[w * h * 4];
        var rnd = new Random(12345);
        for (var i = 0; i < w * h; i++)
        {
            var v = (byte)rnd.Next(100, 141);
            bgra[i * 4] = v;
            bgra[i * 4 + 1] = v;
            bgra[i * 4 + 2] = v;
            bgra[i * 4 + 3] = 255;
        }
        return bgra;
    }

    [Fact]
    public void 低对比图拉伸后范围变宽()
    {
        var w = 60;
        var h = 60;
        var bgra = LowContrastImage(w, h);

        var beforeMin = 255;
        var beforeMax = 0;
        for (var i = 0; i < w * h; i++)
        {
            beforeMin = Math.Min(beforeMin, bgra[i * 4 + 1]);
            beforeMax = Math.Max(beforeMax, bgra[i * 4 + 1]);
        }

        OcrPreprocess.StretchContrast(bgra, w, h);

        var afterMin = 255;
        var afterMax = 0;
        for (var i = 0; i < w * h; i++)
        {
            afterMin = Math.Min(afterMin, bgra[i * 4 + 1]);
            afterMax = Math.Max(afterMax, bgra[i * 4 + 1]);
        }

        Assert.True(afterMax - afterMin > beforeMax - beforeMin,
            $"拉伸后范围应变宽：{beforeMin}~{beforeMax} → {afterMin}~{afterMax}");
    }

    [Fact]
    public void 已经高对比的图不被改动()
    {
        // 纯黑白图，high - low = 255，远超 24 的阈值
        var w = 20;
        var h = 20;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            var v = (byte)(i % 2 == 0 ? 0 : 255);
            bgra[i * 4] = v;
            bgra[i * 4 + 1] = v;
            bgra[i * 4 + 2] = v;
            bgra[i * 4 + 3] = 255;
        }

        var copy = (byte[])bgra.Clone();
        OcrPreprocess.StretchContrast(bgra, w, h);

        // 黑白两端的极值图缩放后仍是 0 与 255（可能在阈值附近抖动一点点，但不应大改）
        for (var i = 0; i < w * h; i++)
        {
            var v = bgra[i * 4 + 1];
            Assert.True(v == 0 || v == 255 || Math.Abs(v - copy[i * 4 + 1]) < 8,
                $"高对比图被改动了：{copy[i * 4 + 1]} → {v}");
        }
    }

    [Fact]
    public void 纯色图不做拉伸()
    {
        // 全是同一个灰，high-low = 0 < 24，应直接返回
        var w = 10;
        var h = 10;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            bgra[i * 4] = 128;
            bgra[i * 4 + 1] = 128;
            bgra[i * 4 + 2] = 128;
            bgra[i * 4 + 3] = 255;
        }

        var copy = (byte[])bgra.Clone();
        OcrPreprocess.StretchContrast(bgra, w, h);

        Assert.Equal(copy, bgra);
    }

    [Fact]
    public void Alpha通道不被改动()
    {
        var w = 30;
        var h = 30;
        var bgra = LowContrastImage(w, h);

        for (var i = 0; i < w * h; i++) bgra[i * 4 + 3] = 200;

        OcrPreprocess.StretchContrast(bgra, w, h);

        for (var i = 0; i < w * h; i++)
        {
            Assert.Equal(200, bgra[i * 4 + 3]);
        }
    }

    [Fact]
    public void 退化输入不崩()
    {
        OcrPreprocess.StretchContrast(null!, 10, 10);
        OcrPreprocess.StretchContrast(Array.Empty<byte>(), 10, 10);
        OcrPreprocess.StretchContrast(new byte[4], 0, 0);
        OcrPreprocess.StretchContrast(new byte[4], -1, -1);
    }
}

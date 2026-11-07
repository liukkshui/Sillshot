using Hangline.Core.ScrollCapture;
using Xunit;

public class ScrollGeometryTests
{
    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-5, 50)]
    public void RejectsNonPositiveSizes(int w, int h)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ScrollGeometry.ValidateFrameSize(w, h));
    }

    [Fact]
    public void AcceptsPositiveSizes()
    {
        ScrollGeometry.ValidateFrameSize(1920, 1080);   // 不抛即通过
    }

    [Theory]
    [InlineData(1920, 16384, 16384)]   // 未超上限
    [InlineData(1920, 20000, 16384)]   // 超 16384，被夹
    [InlineData(8000, 50000, 12500)]   // 100MB / W = 12500 更小，取这个
    public void MaxCanvasHeightClamps(int width, int requested, int expected)
    {
        Assert.Equal(expected, ScrollGeometry.MaxCanvasHeight(width, requested));
    }

    // ---- 以下为补充边界，防止上限换算在边角处溢出或非法 ----

    [Theory]
    [InlineData(0)]
    [InlineData(-100)]
    public void MaxCanvasHeightReturnsZeroForNonPositiveWidth(int width)
    {
        Assert.Equal(0, ScrollGeometry.MaxCanvasHeight(width, 1000));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void MaxCanvasHeightNeverBelowOneForRequested(int requested)
    {
        // 调用方请求 0 或负数时按 1 行兜底：高度为 0 的画布连 WPF BitmapSource 都建不出来。
        Assert.Equal(1, ScrollGeometry.MaxCanvasHeight(1920, requested));
    }

    [Fact]
    public void MaxCanvasHeightCapsAtHardLimitForOnePixelWidth()
    {
        // 宽度 1px 时字节上限给到 2621 万行，必须被 16384 硬上限压住。
        Assert.Equal(ScrollGeometry.MaxHardHeight, ScrollGeometry.MaxCanvasHeight(1, 50000));
    }

    [Fact]
    public void MaxCanvasHeightFor4KWidthStaysWithinByteBudget()
    {
        var h = ScrollGeometry.MaxCanvasHeight(3840, 50000);

        Assert.Equal(ScrollGeometry.MaxCanvasHeight(3840, int.MaxValue), h);
        Assert.True((long)3840 * h <= ScrollGeometry.MaxCanvasPixels,
            $"3840x{h} 超出像素预算");
        Assert.True(h > 0);
    }
}

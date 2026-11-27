using Sillshot.Core;
using Xunit;

public class SurfaceContrastTests
{
    [Fact]
    public void BlackIsZeroAndWhiteIsOne()
    {
        Assert.Equal(0.0, SurfaceContrast.RelativeLuminance(0, 0, 0), 3);
        Assert.Equal(1.0, SurfaceContrast.RelativeLuminance(255, 255, 255), 3);
    }

    [Fact]
    public void GreenOutweighsRedAndBlue()
    {
        // Rec.709：绿通道权重最高，同样 255 亮度绿比红亮。
        var green = SurfaceContrast.RelativeLuminance(0, 255, 0);
        var red = SurfaceContrast.RelativeLuminance(255, 0, 0);
        var blue = SurfaceContrast.RelativeLuminance(0, 0, 255);
        Assert.True(green > red);
        Assert.True(red > blue);
    }

    [Fact]
    public void DarkSurfaceWantsLightForeground()
    {
        Assert.True(SurfaceContrast.UseLightForeground(0.1));
        Assert.True(SurfaceContrast.UseLightForeground(0.49));
    }

    [Fact]
    public void LightSurfaceWantsDarkForeground()
    {
        Assert.False(SurfaceContrast.UseLightForeground(0.51));
        Assert.False(SurfaceContrast.UseLightForeground(0.9));
    }

    [Fact]
    public void AverageOverUniformBufferMatchesSinglePixel()
    {
        // 4x4 全白 BGRA（每像素 4 字节，stride = 16）。
        var w = 4;
        var h = 4;
        var stride = w * 4;
        var buf = new byte[stride * h];
        for (var i = 0; i < buf.Length; i += 4)
        {
            buf[i] = 255;      // B
            buf[i + 1] = 255;  // G
            buf[i + 2] = 255;  // R
            buf[i + 3] = 255;  // A
        }

        Assert.Equal(1.0, SurfaceContrast.AverageLuminance(buf, stride, w, h), 3);
    }

    [Fact]
    public void AverageOverBlackBufferIsZero()
    {
        var buf = new byte[16 * 4];
        for (var i = 3; i < buf.Length; i += 4) buf[i] = 255;   // 只填 alpha，颜色全黑

        Assert.Equal(0.0, SurfaceContrast.AverageLuminance(buf, 16, 4, 4), 3);
    }

    [Fact]
    public void RejectsImpossibleGeometry()
    {
        Assert.Equal(0.5, SurfaceContrast.AverageLuminance(Array.Empty<byte>(), 0, 0, 10));
        Assert.Equal(0.5, SurfaceContrast.AverageLuminance(new byte[8], 4, 10, 1));   // stride 小于 width*4
    }

    [Theory]
    [InlineData("auto", LineColorModeValue.Auto)]
    [InlineData("GREY ", LineColorModeValue.Grey)]
    [InlineData(" grey", LineColorModeValue.Grey)]
    [InlineData("light", LineColorModeValue.Light)]
    [InlineData("Dark", LineColorModeValue.Dark)]
    [InlineData("", LineColorModeValue.Auto)]
    [InlineData(null, LineColorModeValue.Auto)]
    [InlineData("nonsense", LineColorModeValue.Auto)]
    public void NormalizesColorMode(string? input, string expected)
    {
        Assert.Equal(expected, LineColorModeValue.Normalize(input));
    }

    [Fact]
    public void DefaultColorModeIsAuto()
    {
        Assert.Equal(LineColorModeValue.Auto, new AppSettings().LineColorMode);
    }

    [Fact]
    public void GreyIsDescribedAsReadableOnAnyBackground()
    {
        // 中性灰这一档存在的理由就是"深浅背景都看得清"，文案里得说清楚。
        Assert.Contains("推荐", LineColorModeValue.Describe(LineColorModeValue.Grey));
    }
}

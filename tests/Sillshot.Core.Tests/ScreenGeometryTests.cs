using Sillshot.Core;
using Xunit;

public class ScreenGeometryTests
{
    [Fact]
    public void PrimaryAt125PercentUsesDipWidth()
    {
        var g = new ScreenGeometry(0, 0, 1920, 1080, 1.25);

        Assert.Equal(new PixelRect(0, 0, 1920, 1080), g.PhysicalBounds);
        Assert.Equal(1536, g.DipWidth, 3);
        Assert.Equal(864, g.DipHeight, 3);
        Assert.Equal(1536, g.ToDip(1920), 3);
        Assert.Equal(1920, g.ToPhysical(1536));
    }

    [Fact]
    public void LeftMonitorWithNegativeX()
    {
        var g = new ScreenGeometry(-1920, 0, 1920, 1080, 1.0);

        Assert.Equal(-1920, g.PhysicalBounds.Left);
        Assert.Equal(0, g.PhysicalBounds.Right);
        Assert.Equal(1920, g.DipWidth, 3);

        var placement = g.PlacementRect(3);
        Assert.Equal(-1920, placement.Left);
        Assert.Equal(0, placement.Right);
        Assert.Equal(3, placement.Height);
    }

    [Fact]
    public void RightMonitorAtX1920WithDifferentScale()
    {
        var g = new ScreenGeometry(1920, 0, 2560, 1440, 1.5);

        Assert.Equal(1920, g.PhysicalBounds.Left);
        Assert.Equal(4480, g.PhysicalBounds.Right);
        Assert.Equal(2560 / 1.5, g.DipWidth, 3);
        Assert.Equal(1440 / 1.5, g.DipHeight, 3);

        var placement = g.PlacementRect(3);
        Assert.Equal(1920, placement.Left);
        Assert.Equal(4480, placement.Right);
        Assert.Equal(5, placement.Height); // 3 DIP * 1.5 = 4.5 px，就近取整（.5 远离零）
    }

    [Fact]
    public void FourKMonitorAt150Percent()
    {
        var g = new ScreenGeometry(0, 0, 3840, 2160, 1.5);

        Assert.Equal(2560, g.DipWidth, 3);
        Assert.Equal(1440, g.DipHeight, 3);
        Assert.Equal(5, g.PlacementRect(3).Height);
        Assert.Equal(3840, g.PlacementRect(3).Width);
    }

    [Fact]
    public void ScaleOneIsIdentity()
    {
        var g = new ScreenGeometry(100, 200, 800, 600, 1.0);

        Assert.Equal(new PixelRect(100, 200, 800, 220), g.PlacementRect(220));
        Assert.Equal(800, g.DipWidth, 3);
        Assert.Equal(600, g.DipHeight, 3);
        Assert.Equal(3, g.ToPhysical(3));
        Assert.Equal(3, g.ToDip(3), 3);
        Assert.Equal(g.PhysicalBounds, g.PlacementRect(g.DipHeight));
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.25, 3)]
    [InlineData(0, 0, 1920, 1080, 1.25, 220)]
    [InlineData(0, 0, 3840, 2160, 1.5, 220)]
    [InlineData(-1920, 0, 1920, 1080, 1.0, 3)]
    [InlineData(1920, 0, 2560, 1440, 1.5, 44)]
    [InlineData(0, 0, 1920, 1080, 1.25, 99999)]
    public void PlacementNeverExceedsOwnMonitor(int left, int top, int width, int height, double scale, double heightDip)
    {
        var g = new ScreenGeometry(left, top, width, height, scale);
        var placement = g.PlacementRect(heightDip);

        Assert.True(g.PhysicalBounds.Contains(placement), $"{placement} 超出 {g.PhysicalBounds}");
        Assert.Equal(g.PhysicalBounds.Left, placement.Left);
        Assert.Equal(g.PhysicalBounds.Top, placement.Top);
        Assert.Equal(g.PhysicalBounds.Width, placement.Width);
        Assert.InRange(placement.Height, 1, g.PhysicalBounds.Height);
    }

    [Theory]
    [InlineData(1.0, 3)]
    [InlineData(1.25, 4)] // 3 DIP 在 125% 下是 3.75px
    [InlineData(1.5, 5)]
    [InlineData(1.75, 5)]
    [InlineData(2.0, 6)]
    public void HotspotHeightRoundsUpToWholePixels(double scale, int expected)
    {
        var g = new ScreenGeometry(0, 0, 1920, 1080, scale);
        Assert.Equal(expected, g.PlacementRect(3).Height);
    }

    [Fact]
    public void ToPhysicalNeverReturnsZero()
    {
        var g = new ScreenGeometry(0, 0, 1920, 1080, 1.25);
        Assert.Equal(1, g.ToPhysical(0.1));
    }

    [Fact]
    public void WithScaleKeepsPhysicalBoundsAndUpdatesDip()
    {
        var g125 = new ScreenGeometry(0, 0, 1920, 1080, 1.25);
        var g150 = g125.WithScale(1.5);

        Assert.Equal(g125.PhysicalBounds, g150.PhysicalBounds);
        Assert.Equal(1280, g150.DipWidth, 3);
        Assert.Equal(720, g150.DipHeight, 3);
        Assert.Equal(5, g150.PlacementRect(3).Height);
        Assert.Equal(new PixelRect(0, 0, 1920, 5), g150.PlacementRect(3));
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.25)]
    [InlineData(0, 0, 3840, 2160, 1.5)]
    [InlineData(-1920, 120, 1920, 1080, 1.0)]
    public void FullMonitorPlacementFromDipHeight(int left, int top, int width, int height, double scale)
    {
        var g = new ScreenGeometry(left, top, width, height, scale);
        Assert.Equal(g.PhysicalBounds, g.PlacementRect(g.DipHeight));
    }

    [Fact]
    public void RejectsInvalidInputs()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenGeometry(0, 0, 0, 1080, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenGeometry(0, 0, 1920, -1, 1.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenGeometry(0, 0, 1920, 1080, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenGeometry(0, 0, 1920, 1080, -1.25));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenGeometry(0, 0, 1920, 1080, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScreenGeometry(0, 0, 1920, 1080, double.PositiveInfinity));
    }
}

using Sillshot.Core;
using Xunit;

public class PegLayoutTests
{
    [Theory]
    [InlineData(20, 44.0)]
    [InlineData(40, 88.0)]
    [InlineData(90, 198.0)]
    public void PercentOfLineHeight(int percent, double expected)
    {
        Assert.Equal(expected, PegLayout.MaxFrameHeight(percent), 3);
    }

    [Theory]
    [InlineData(8, 9)]
    [InlineData(9, 9)]
    [InlineData(11, 11)]
    [InlineData(16, 16)]
    [InlineData(20, 16)]
    public void ClampsFontSize(int input, int expected)
    {
        Assert.Equal(expected, PegLayout.NoteFontSize(input));
    }
}

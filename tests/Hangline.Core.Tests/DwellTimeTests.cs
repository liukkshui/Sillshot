using Hangline.Core;
using Xunit;

/// <summary>
/// 晾衣绳「弹出停留时间」的换算规则：设置里按秒存（默认 1.5），
/// 引擎按毫秒用；所有夹紧都收敛在这一个纯函数里，UI 与视图不各写一份。
/// </summary>
public class DwellTimeTests
{
    [Fact]
    public void DefaultIsOneAndAHalfSeconds()
    {
        Assert.Equal(1.5, DwellTime.DefaultSeconds, 3);
        Assert.Equal(1500, DwellTime.DwellMs(DwellTime.DefaultSeconds));
    }

    [Theory]
    [InlineData(0.5, 500)]
    [InlineData(1.0, 1000)]
    [InlineData(1.5, 1500)]
    [InlineData(2.0, 2000)]
    [InlineData(3.5, 3500)]
    [InlineData(10.0, 10000)]
    public void ConvertsSecondsToMilliseconds(double seconds, int expected)
    {
        Assert.Equal(expected, DwellTime.DwellMs(seconds));
    }

    [Theory]
    [InlineData(0.0, 500)]      // 低于下限 → 夹到 0.5 秒
    [InlineData(-3.0, 500)]     // 手改 JSON 填负数也不该变成负延迟
    [InlineData(0.4, 500)]
    [InlineData(20.0, 10000)]   // 高于上限 → 夹到 10 秒
    [InlineData(3600.0, 10000)]
    public void ClampsToSupportedRange(double seconds, int expected)
    {
        Assert.Equal(expected, DwellTime.DwellMs(seconds));
    }

    [Theory]
    [InlineData(0.5, 0.5)]
    [InlineData(1.5, 1.5)]
    [InlineData(10.0, 10.0)]
    [InlineData(0.0, 0.5)]
    [InlineData(-1.0, 0.5)]
    [InlineData(99.0, 10.0)]
    public void ClampsSecondsForTheSlider(double seconds, double expected)
    {
        Assert.Equal(expected, DwellTime.ClampSeconds(seconds), 3);
    }

    [Fact]
    public void ClampSecondsIsSharedWithTheSliderBounds()
    {
        // 滑块两端必须跟夹紧区间一致，否则用户把滑块拖到端点却得不到那个值。
        Assert.Equal(DwellTime.MinSeconds, DwellTime.ClampSeconds(DwellTime.MinSeconds), 3);
        Assert.Equal(DwellTime.MaxSeconds, DwellTime.ClampSeconds(DwellTime.MaxSeconds), 3);
        Assert.Equal(500, DwellTime.DwellMs(DwellTime.MinSeconds));
        Assert.Equal(10000, DwellTime.DwellMs(DwellTime.MaxSeconds));
    }
}

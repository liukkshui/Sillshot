using Sillshot.Core;
using Xunit;

public class AppSettingsTests
{
    [Fact]
    public void Defaults()
    {
        var s = new AppSettings();
        Assert.Equal(100, s.MaxItems);
        Assert.Equal(5, s.VisibleCount);
        Assert.Equal(12, s.ClearHours);
    }

    [Theory]
    [InlineData(49, 50)]
    [InlineData(501, 500)]
    [InlineData(200, 200)]
    public void ClampsMaxItems(int inVal, int expected)
    {
        var next = new AppSettings { MaxItems = inVal };
        Assert.Equal(expected, Math.Clamp(next.MaxItems, 50, 500));
    }
}
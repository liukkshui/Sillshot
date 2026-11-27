using Sillshot.Core;
using Xunit;

public class AnimationTests
{
    [Fact]
    public void UsesPreferredWhenInstalled()
    {
        var installed = new[] { "Segoe UI", "Microsoft YaHei UI", "Arial" };
        Assert.Equal("Microsoft YaHei UI", Animation.PickFontFamily(installed, "Microsoft YaHei UI"));
    }

    [Fact]
    public void FallsBackThroughChain()
    {
        var installed = new[] { "Arial", "Segoe UI" };
        Assert.Equal("Segoe UI", Animation.PickFontFamily(installed, "不存在的字体"));
    }

    [Fact]
    public void FallsBackToFirstWhenNothingMatches()
    {
        var installed = new[] { "Arial" };
        Assert.Equal("Arial", Animation.PickFontFamily(installed, "不存在的字体"));
    }
}

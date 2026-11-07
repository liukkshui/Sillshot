using Sillshot.Core;
using Xunit;

/// <summary>「悬停采纳窗口」的取舍规则（v0.3.2）。</summary>
public class WindowPickPolicyTests
{
    [Theory]
    [InlineData(800, 600, true)]
    [InlineData(100, 50, true)]
    [InlineData(24, 24, true)]      // 恰好到最小尺寸
    [InlineData(23, 600, false)]    // 一边不够
    [InlineData(800, 23, false)]
    [InlineData(5, 5, false)]       // 细缝不采纳
    [InlineData(0, 0, false)]
    public void AdoptableBySize(int w, int h, bool expected)
    {
        Assert.Equal(expected, WindowPickPolicy.IsAdoptable(w, h));
    }

    [Fact]
    public void ExcludesOwnProcess()
    {
        Assert.True(WindowPickPolicy.ShouldExclude(isSameProcess: true, isVisible: true));
        Assert.False(WindowPickPolicy.ShouldExclude(isSameProcess: false, isVisible: true));
    }

    [Fact]
    public void ExcludesInvisible()
    {
        Assert.True(WindowPickPolicy.ShouldExclude(isSameProcess: false, isVisible: false));
    }

    [Fact]
    public void AdoptsOnlyLargeEnoughForeignVisibleWindows()
    {
        Assert.True(WindowPickPolicy.ShouldAdopt(800, 600, isSameProcess: false, isVisible: true));
        // 自己的窗口 → 不采纳
        Assert.False(WindowPickPolicy.ShouldAdopt(800, 600, isSameProcess: true, isVisible: true));
        // 不可见 → 不采纳
        Assert.False(WindowPickPolicy.ShouldAdopt(800, 600, isSameProcess: false, isVisible: false));
        // 太小 → 不采纳
        Assert.False(WindowPickPolicy.ShouldAdopt(10, 10, isSameProcess: false, isVisible: true));
    }

    [Fact]
    public void ToFrameLocalSubtractsOrigin()
    {
        // 窗口在虚拟屏 (100,50)-(900,650)，冻结帧原点 (0,0)
        var (x, y, w, h) = WindowPickPolicy.ToFrameLocal(100, 50, 900, 650, 0, 0);
        Assert.Equal(100, x);
        Assert.Equal(50, y);
        Assert.Equal(800, w);
        Assert.Equal(600, h);
    }

    [Fact]
    public void ToFrameLocalHandlesNegativeOrigin()
    {
        // 多屏时冻结帧原点可能是负的
        var (x, y, w, h) = WindowPickPolicy.ToFrameLocal(100, 50, 900, 650, -200, -100);
        Assert.Equal(300, x);
        Assert.Equal(150, y);
        Assert.Equal(800, w);
        Assert.Equal(600, h);
    }

    [Fact]
    public void ToFrameLocalNeverNegativeSize()
    {
        var (_, _, w, h) = WindowPickPolicy.ToFrameLocal(500, 400, 400, 300, 0, 0);
        Assert.Equal(0, w);
        Assert.Equal(0, h);
    }
}

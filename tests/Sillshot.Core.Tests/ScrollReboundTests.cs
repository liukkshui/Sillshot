using Sillshot.Core;
using Xunit;

/// <summary>
/// 两端弹性回弹的纯逻辑（v0.3.5）。
///
/// 语义：拖动/滚轮可以把偏移推过合法区间（最多 OverscrollSlack），
/// 松手后要能知道「当前越界到什么程度、应该弹回哪里」，由 UI 层用弹簧动画演过去。
/// </summary>
public class ScrollReboundTests
{
    private static ScrollLayout WithCount(int count, double width = 1000, int visible = 5)
    {
        var layout = new ScrollLayout(width, visible, 1);
        layout.SetItemCount(count);
        return layout;
    }

    [Fact]
    public void LegalOffsetIsNotOverscrolled()
    {
        var layout = WithCount(10);
        layout.Offset = 0;
        Assert.False(layout.IsOverscrolled);
        Assert.Equal(0, layout.ReboundTarget, 6);

        layout.Offset = 500;
        Assert.False(layout.IsOverscrolled);
        Assert.Equal(500, layout.ReboundTarget, 6);
    }

    [Fact]
    public void LeftOverscrollTargetsZero()
    {
        var layout = WithCount(10);
        layout.Offset = -30;

        Assert.True(layout.IsOverscrolled);
        Assert.Equal(0, layout.ReboundTarget, 6);
        Assert.Equal(30, layout.OverscrollDistance, 6);   // 离合法位置多远
    }

    [Fact]
    public void RightOverscrollTargetsMaxOffset()
    {
        var layout = WithCount(10);   // MaxOffset = 10*200 - 1000 = 1000
        layout.Offset = 1030;

        Assert.True(layout.IsOverscrolled);
        Assert.Equal(layout.MaxOffset, layout.ReboundTarget, 6);
        Assert.Equal(30, layout.OverscrollDistance, 6);
    }

    [Fact]
    public void OverscrollDistanceIsZeroWhenLegal()
    {
        var layout = WithCount(10);
        layout.Offset = 200;
        Assert.Equal(0, layout.OverscrollDistance, 6);
    }

    [Fact]
    public void NoScrollRangeMeansAlwaysLegalAtZero()
    {
        // 只有一屏（5 张）时 MaxOffset = 0，任何正偏移都是越界。
        var layout = WithCount(5);
        Assert.Equal(0, layout.MaxOffset, 6);
        Assert.False(layout.IsOverscrolled);       // 初始 0 合法
        Assert.Equal(0, layout.ReboundTarget, 6);

        layout.Offset = 20;
        Assert.True(layout.IsOverscrolled);
        Assert.Equal(0, layout.ReboundTarget, 6);
    }

    [Fact]
    public void EmptyListIsAlwaysLegalAtZero()
    {
        var layout = WithCount(0);
        Assert.Equal(0, layout.MaxOffset, 6);
        layout.Offset = 0;
        Assert.False(layout.IsOverscrolled);
        Assert.Equal(0, layout.ReboundTarget, 6);
    }
}

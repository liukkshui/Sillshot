using Hangline.Core;
using Xunit;

public class ViewportPageTests
{
    [Fact]
    public void Defaults_VisibleCount()
    {
        var p = new ViewportPage(5);
        Assert.Equal(5, p.VisibleCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void SetLength_KeepBound_NoClamp(int length)
    {
        var p = new ViewportPage(5);
        Assert.False(p.SetLength(length));
        Assert.Equal(0, p.Offset);
        Assert.Equal(length, p.Count);
    }

    [Fact]
    public void SetLength_ClampsBack_WhenOffsetTooFar()
    {
        var p = new ViewportPage(5);
        p.SetLength(20);      // 合法范围 [0,15]
        p.ScrollBy(19);       // → offset 15
        Assert.Equal(15, p.Offset);

        // 条目被删到只剩 3：offset 必须回落到 0
        Assert.True(p.SetLength(3));
        Assert.Equal(0, p.Offset);
    }

    [Fact]
    public void SetLength_AfterShrink_ClampsToTailWindow()
    {
        var p = new ViewportPage(5);
        p.SetLength(10);
        p.ScrollBy(20);       // → 5 (max start)
        Assert.Equal(5, p.Offset);

        p.SetLength(6);       // max start = 1
        Assert.Equal(1, p.Offset);
        Assert.Equal(5, p.Count);
    }

    [Fact]
    public void ScrollBy_NeverExceedsBound()
    {
        var p = new ViewportPage(5);
        p.SetLength(20);   // 合法 0..15

        var hit = p.ScrollBy(1000);
        Assert.Equal(15, hit);
        Assert.Equal(15, p.Offset);
        Assert.Equal(5, p.Count);
        Assert.Equal(20, p.EndExclusive);

        hit = p.ScrollBy(-1000);
        Assert.Equal(0, hit);
        Assert.Equal(0, p.Offset);
        Assert.Equal(5, p.Count);
    }

    [Fact]
    public void ScrollBy_StepsWithinWindow()
    {
        var p = new ViewportPage(5);
        p.SetLength(20);

        Assert.Equal(1, p.ScrollBy(1));
        Assert.Equal(4, p.ScrollBy(3));
        Assert.Equal(3, p.ScrollBy(-1));
    }

    [Fact]
    public void VisibleCount_Change_ReclampsOffset()
    {
        var p = new ViewportPage(5);
        p.SetLength(20);
        p.ScrollBy(100);        // → 15
        Assert.Equal(15, p.Offset);

        // 每屏显示数提到 20 → 全屏可见，offset 应被拉回 0
        p.VisibleCount = 20;
        Assert.True(p.SetLength(20));
        Assert.Equal(0, p.Offset);
        Assert.Equal(20, p.Count);
    }

    [Fact]
    public void ClampOffset_Static_Rules()
    {
        // 空列表 → 0
        Assert.Equal(0, ViewportPage.ClampOffset(0, 5, 7));
        // 少于/等于一屏 → 0
        Assert.Equal(0, ViewportPage.ClampOffset(4, 5, 3));
        Assert.Equal(0, ViewportPage.ClampOffset(5, 5, 4));
        // 超出上限往回夹
        Assert.Equal(15, ViewportPage.ClampOffset(20, 5, 19));
        // 负数夹到 0
        Assert.Equal(0, ViewportPage.ClampOffset(20, 5, -3));
    }

    [Fact]
    public void CanScrollMore_ReflectsHiddenItems()
    {
        var p = new ViewportPage(5);
        p.SetLength(20);
        p.ScrollBy(15);          // 已在尾页
        Assert.Equal(5, p.Count);
        Assert.Equal(20, p.Length);
        Assert.True(p.CanScrollMore);   // 相对『全部条目』仍有隐藏（这条语义：Length>Count）

        var all = new ViewportPage(5);
        all.SetLength(3);
        Assert.Equal(3, all.Count);
        Assert.False(all.CanScrollMore);
    }
}
using Hangline.Core;
using Xunit;

/// <summary>
/// 新增内容后「自动跳到最新一张」的视口定位（v0.3.6）。
///
/// 语义：新图落库后，视口应该移到能看见它的位置，用户不用手动翻。
/// 注意排序是「钉住优先 → 创建时间倒序」，所以新图通常在最前；但被钉住的旧图
/// 可能排在它前面，此时新图不是第 0 条，单纯回 0 会看不到它。
/// </summary>
public class ViewportJumpTests
{
    private static ViewportPage Page(int length, int visible = 5)
    {
        var p = new ViewportPage(visible);
        p.SetLength(length);
        return p;
    }

    [Fact]
    public void JumpToItemAtStartIsNoOp()
    {
        var p = Page(10);
        // 第 0 条本来就在首屏里，不该动视口。
        Assert.False(p.JumpToItem(0));
        Assert.Equal(0, p.Offset);
    }

    [Fact]
    public void JumpsForwardToRevealItem()
    {
        var p = Page(10);
        // 第 8 条不在首屏（首屏 0..4），跳跃后应该能看到它
        Assert.True(p.JumpToItem(8));
        Assert.True(p.Offset <= 8 && 8 < p.Offset + p.VisibleCount,
            $"offset={p.Offset} 应让第 8 条可见");
    }

    [Fact]
    public void JumpsBackwardToRevealItem()
    {
        var p = Page(10);
        p.ScrollBy(5);   // 移到 5..9
        Assert.True(p.JumpToItem(2));
        Assert.True(p.Offset <= 2 && 2 < p.Offset + p.VisibleCount,
            $"offset={p.Offset} 应让第 2 条可见");
    }

    [Fact]
    public void AlreadyVisibleIsNoOp()
    {
        var p = Page(10);
        p.ScrollBy(2);
        Assert.False(p.JumpToItem(3));   // 3 已在 2..6 里
        Assert.Equal(2, p.Offset);
    }

    [Fact]
    public void OutOfRangeIndexIsIgnored()
    {
        var p = Page(10);
        p.ScrollBy(3);
        Assert.False(p.JumpToItem(-1));
        Assert.False(p.JumpToItem(10));   // 越界
        Assert.Equal(3, p.Offset);        // 不动
    }

    [Fact]
    public void EmptyListIsSafe()
    {
        var p = Page(0);
        Assert.False(p.JumpToItem(0));
        Assert.Equal(0, p.Offset);
    }

    [Fact]
    public void FewerThanOneScreenAlwaysStartsAtZero()
    {
        var p = Page(3);   // 只有 3 条，一屏放得下
        Assert.Equal(0, p.Offset);
        Assert.False(p.JumpToItem(2));   // 本来就看得见
        Assert.Equal(0, p.Offset);
    }

    [Fact]
    public void JumpToLastItemShowsTheTail()
    {
        var p = Page(10);
        Assert.True(p.JumpToItem(9));
        // 最后一条应在视口内，且 offset 被夹到合法上界
        Assert.True(9 < p.Offset + p.VisibleCount);
        Assert.Equal(5, p.Offset);   // max(0, 10-5)
    }
}

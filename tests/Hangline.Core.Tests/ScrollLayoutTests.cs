using Hangline.Core;
using Xunit;

/// <summary>
/// 晾衣绳横向无极滚动布局（<see cref="ScrollLayout"/>）的单元测试。
///
/// 统一取：「视口宽 1000、每屏 5 条可见、两侧各 2 条溢出」→ 条目宽 = 1000/5 = 200。
/// 10 条时总宽 2000、可滚区间 [0, 1000]，初始窗口是 0..6（5 完整 + 右侧 2 溢出）。
/// </summary>
public class ScrollLayoutTests
{
    private const double ViewportWidth = 1000;
    private const int VisibleCount = 5;
    private const int Overflow = 2;

    /// <summary>按统一尺寸建一个装了 <paramref name="itemCount"/> 条目的布局。</summary>
    private static ScrollLayout WithCount(int itemCount)
    {
        var layout = new ScrollLayout(ViewportWidth, VisibleCount, Overflow);
        layout.SetItemCount(itemCount);
        return layout;
    }

    [Fact]
    public void EmptyList_HasNoVisibleIndices()
    {
        var layout = WithCount(0);

        Assert.Equal(0, layout.ItemCount);
        Assert.Equal(0, layout.MaxOffset, 6);
        Assert.Empty(layout.VisibleIndices());
        // 空列表的合法区间是 [0,0]，但回弹期仍可能短暂越界到 Slack，Settle 负责拉回。
        layout.Offset = 500;
        Assert.Equal(ScrollLayout.OverscrollSlack, layout.Offset, 6);
        Assert.True(layout.Settle());
        Assert.Equal(0, layout.Offset, 6);
    }

    [Fact]
    public void ExactlyOneScreen_FiveIndices_NoScrollRange()
    {
        var layout = WithCount(5);

        Assert.Equal(200, layout.ItemWidth, 6);   // 1000 / 5
        Assert.Equal(0, layout.MaxOffset, 6);     // 总宽 1000 - 视口 1000
        Assert.Equal(5, layout.VisibleIndices().Count);
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, layout.VisibleIndices());
    }

    [Fact]
    public void TenItems_InitiallySevenIndices_XStrictlyIncreasing()
    {
        var layout = WithCount(10);

        Assert.Equal(2000, layout.ContentWidth, 6);
        Assert.Equal(1000, layout.MaxOffset, 6);  // 10*200 - 1000

        var visible = layout.VisibleIndices();
        Assert.Equal(7, visible.Count);           // 5 完整 + 右侧 2 溢出
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, visible);

        // 每个索引的 x 严格递增（等宽条目按顺序排）
        for (var i = 1; i < visible.Count; i++)
        {
            Assert.True(
                layout.XOf(visible[i]) > layout.XOf(visible[i - 1]),
                $"索引 {visible[i - 1]} 与 {visible[i]} 的 x 未严格递增");
        }

        Assert.Equal(0, layout.XOf(0), 6);
        Assert.Equal(200, layout.XOf(1), 6);
        Assert.Equal(1200, layout.XOf(6), 6);
    }

    [Fact]
    public void TenItems_AtRightEnd_LeftOverflowIsTwo_NoOutOfRangeIndices()
    {
        var layout = WithCount(10);

        layout.ScrollByPixels(1200);              // 部分越界（夹到 MaxOffset + Slack）
        Assert.True(layout.Settle());             // 回弹到合法上界
        Assert.Equal(1000, layout.Offset, 6);     // = MaxOffset

        var visible = layout.VisibleIndices();
        Assert.Equal(7, visible.Count);
        Assert.Equal(new[] { 3, 4, 5, 6, 7, 8, 9 }, visible);
        Assert.DoesNotContain(visible, i => i < 0 || i >= layout.ItemCount);

        // 左侧 2 项溢出：3、4 的 x 为负；首条完整可见（5）的 x 恰为 0
        Assert.True(layout.XOf(3) < 0);
        Assert.True(layout.XOf(4) < 0);
        Assert.Equal(0, layout.XOf(5), 6);
    }

    [Fact]
    public void ScrollByPixels_KeepsFractionalOffset_NotRoundedToItem()
    {
        var layout = WithCount(10);

        layout.ScrollByPixels(37.5);

        Assert.Equal(37.5, layout.Offset, 6);     // 连续滚动，不取整
        Assert.Equal(-37.5, layout.XOf(0), 6);    // 第 0 条被左缘裁掉 37.5
        Assert.Equal(162.5, layout.XOf(1), 6);
        // 多滚几次仍是连续值
        layout.ScrollByPixels(0.25);
        Assert.Equal(37.75, layout.Offset, 6);
    }

    [Fact]
    public void ScrollByPixels_ClampsToOverscrollSlack_OnBothEnds()
    {
        var left = WithCount(10);
        left.ScrollByPixels(-100);
        Assert.Equal(-ScrollLayout.OverscrollSlack, left.Offset, 6);
        left.ScrollByPixels(-1000);
        Assert.Equal(-ScrollLayout.OverscrollSlack, left.Offset, 6);

        var right = WithCount(10);
        right.ScrollByPixels(10_000);
        Assert.Equal(right.MaxOffset + ScrollLayout.OverscrollSlack, right.Offset, 6);
        right.ScrollByPixels(10_000);
        Assert.Equal(right.MaxOffset + ScrollLayout.OverscrollSlack, right.Offset, 6);
    }

    [Fact]
    public void Settle_PullsBackAndReportsAnimation_WhenOutOfRange()
    {
        var layout = WithCount(10);

        // 左越界 → 拉回 0
        layout.ScrollByPixels(-30);
        Assert.Equal(-30, layout.Offset, 6);
        Assert.True(layout.Settle());
        Assert.Equal(0, layout.Offset, 6);
        Assert.False(layout.Settle());            // 已合法，无需动画

        // 右越界 → 拉回 MaxOffset
        layout.ScrollByPixels(1020);
        Assert.Equal(1020, layout.Offset, 6);
        Assert.True(layout.Settle());
        Assert.Equal(layout.MaxOffset, layout.Offset, 6);
        Assert.False(layout.Settle());
    }

    [Fact]
    public void OffsetSetter_ClampsIntoLegalPlusSlackRange()
    {
        var layout = WithCount(10);

        layout.Offset = 37.5;
        Assert.Equal(37.5, layout.Offset, 6);

        layout.Offset = 5000;
        Assert.Equal(layout.MaxOffset + ScrollLayout.OverscrollSlack, layout.Offset, 6);

        layout.Offset = -5000;
        Assert.Equal(-ScrollLayout.OverscrollSlack, layout.Offset, 6);
    }

    [Fact]
    public void SetItemCount_ShrinkPullsOffsetBackIntoRange()
    {
        var layout = WithCount(10);
        layout.ScrollByPixels(1000);
        layout.Settle();                           // Offset = 1000
        Assert.Equal(1000, layout.Offset, 6);

        layout.SetItemCount(5);                    // 只剩一屏 → MaxOffset = 0
        Assert.Equal(5, layout.ItemCount);
        Assert.Equal(0, layout.MaxOffset, 6);
        Assert.Equal(0, layout.Offset, 6);
    }

    [Fact]
    public void SetViewportWidth_RecalculatesItemWidthAndMaxOffset()
    {
        var layout = WithCount(10);

        layout.SetViewportWidth(1200);             // 条目宽 = 1200/5 = 240
        Assert.Equal(240, layout.ItemWidth, 6);
        Assert.Equal(1200, layout.MaxOffset, 6);
        Assert.Equal(10, layout.ItemCount);        // 条目数不受视口宽影响
    }

    [Fact]
    public void OverflowWindow_IsSymmetricAtBothEnds()
    {
        var layout = WithCount(10);

        // 初始：右侧 2 溢出、左侧无（不返回负索引）
        var head = layout.VisibleIndices();
        Assert.Equal(2, head.Count(i => layout.XOf(i) >= ViewportWidth));

        // 最右：左侧 2 溢出、右侧无（不返回 >= ItemCount 的索引）
        layout.ScrollByPixels(1000);
        layout.Settle();
        var tail = layout.VisibleIndices();
        Assert.Equal(2, tail.Count(i => layout.XOf(i) < 0));
    }
}

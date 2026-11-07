using Hangline.Core;
using Xunit;

/// <summary>
/// 聚光灯 / 高亮的遮罩几何（v0.4.1 Task 5）。
///
/// 语义是「选区之外压暗、选区保持明亮」，所以判断的核心是
/// **一个点是否落在洞里**（洞 = 保持明亮的区域）。这里只测纯逻辑部分。
/// </summary>
public class SpotlightMaskTests
{
    // ---------- 矩形洞 ----------

    [Fact]
    public void RectHoleContainsInteriorPoints()
    {
        Assert.True(SpotlightMask.HoleContains(10, 20, 100, 50, false, 60, 45));   // 正中
        Assert.True(SpotlightMask.HoleContains(10, 20, 100, 50, false, 10, 20));   // 左上角（含边界）
        Assert.True(SpotlightMask.HoleContains(10, 20, 100, 50, false, 109.9, 69.9));
    }

    [Fact]
    public void RectHoleExcludesOutsidePoints()
    {
        Assert.False(SpotlightMask.HoleContains(10, 20, 100, 50, false, 9.9, 45));    // 左外
        Assert.False(SpotlightMask.HoleContains(10, 20, 100, 50, false, 60, 19.9));   // 上外
        Assert.False(SpotlightMask.HoleContains(10, 20, 100, 50, false, 110.1, 45));  // 右外
        Assert.False(SpotlightMask.HoleContains(10, 20, 100, 50, false, 60, 70.1));   // 下外
    }

    // ---------- 椭圆洞 ----------

    [Fact]
    public void EllipseHoleContainsCenterButNotCorners()
    {
        // 椭圆洞：中心亮，四角暗（内接椭圆不会盖到外接矩形的角上）。
        const double x = 0, y = 0, w = 100, h = 50;
        Assert.True(SpotlightMask.HoleContains(x, y, w, h, true, 50, 25));    // 中心

        // 四角都在椭圆外——这正是「椭圆挖洞」与「矩形挖洞」的语义差别。
        Assert.False(SpotlightMask.HoleContains(x, y, w, h, true, 0, 0));      // 左上
        Assert.False(SpotlightMask.HoleContains(x, y, w, h, true, 100, 0));    // 右上
        Assert.False(SpotlightMask.HoleContains(x, y, w, h, true, 0, 50));     // 左下
        Assert.False(SpotlightMask.HoleContains(x, y, w, h, true, 100, 50));   // 右下
    }

    [Fact]
    public void EllipseHoleStillContainsEdgeMidpoints()
    {
        // 椭圆与矩形外接框在四条边的中点处相切，这些点必须在洞内。
        const double x = 0, y = 0, w = 100, h = 50;
        Assert.True(SpotlightMask.HoleContains(x, y, w, h, true, 50, 0));    // 上
        Assert.True(SpotlightMask.HoleContains(x, y, w, h, true, 100, 25));  // 右
        Assert.True(SpotlightMask.HoleContains(x, y, w, h, true, 50, 50));   // 下
        Assert.True(SpotlightMask.HoleContains(x, y, w, h, true, 0, 25));    // 左
    }

    [Fact]
    public void EllipseHoleIsWiderThanTallOnASquashedRect()
    {
        // 拿一个 100x10 的扁椭圆：它横向很长、纵向很扁，
        // 所以 (90, 5) 在内而 (90, 45) 在外（后者是外接矩形内、椭圆外的点）。
        Assert.True(SpotlightMask.HoleContains(0, 0, 100, 10, true, 90, 5));
        Assert.False(SpotlightMask.HoleContains(0, 0, 100, 50, true, 90, 45));
    }

    // ---------- 退化输入 ----------

    [Fact]
    public void DegenerateHolesContainNothing()
    {
        // 零面积洞等于「没挖洞」，任何点都不算在洞内（全图都压暗）。
        Assert.False(SpotlightMask.HoleContains(0, 0, 0, 50, false, 0, 0));
        Assert.False(SpotlightMask.HoleContains(0, 0, 50, 0, false, 0, 0));
        Assert.False(SpotlightMask.HoleContains(0, 0, 0, 0, true, 0, 0));
        Assert.False(SpotlightMask.HoleContains(0, 0, -50, -50, false, -10, -10));
    }

    [Fact]
    public void NaNInputsDoNotThrow()
    {
        Assert.False(SpotlightMask.HoleContains(0, 0, 100, 50, false, double.NaN, 10));
        Assert.False(SpotlightMask.HoleContains(0, 0, double.NaN, 50, false, 10, 10));
    }

    // ---------- 不透明度 ----------

    [Fact]
    public void DimOpacityIsClampedToUnitRange()
    {
        // 暗度用户可调，必须夹到 [0,1]：负数等于没压暗、大于 1 会画成黑块。
        Assert.Equal(0.0, SpotlightMask.ClampOpacity(-3), 6);
        Assert.Equal(1.0, SpotlightMask.ClampOpacity(3), 6);
        Assert.Equal(0.64, SpotlightMask.ClampOpacity(0.64), 6);
        Assert.Equal(0.0, SpotlightMask.ClampOpacity(double.NaN), 6);
    }
}

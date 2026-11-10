using Hangline.Core;
using Xunit;

/// <summary>
/// 四角独立圆角（v0.5.0 阶段一 Task A）：对齐 Snow Shot 的
/// <c>SnowCanvasCornerRadii{ topLeft, topRight, bottomRight, bottomLeft }</c>。
/// 纯逻辑，不碰 WPF；编辑器 UI 层拿到四个数值后自己画圆角矩形。
/// </summary>
public class CornerRadiiTests
{
    // ---------- 构造与零值 ----------

    [Fact]
    public void ZeroHasAllFourCornersAtZero()
    {
        var z = CornerRadii.Zero;
        Assert.Equal(0, z.TopLeft, 6);
        Assert.Equal(0, z.TopRight, 6);
        Assert.Equal(0, z.BottomRight, 6);
        Assert.Equal(0, z.BottomLeft, 6);
        Assert.True(z.IsZero);
    }

    [Fact]
    public void IsZeroIsTrueOnlyWhenAllFourCornersAreZero()
    {
        // 只有一个角非 0 也不算直角，否则「全 0 = 直角」的判定会把圆角画丢。
        Assert.True(new CornerRadii(0, 0, 0, 0).IsZero);
        Assert.False(new CornerRadii(6, 0, 0, 0).IsZero);
        Assert.False(new CornerRadii(0, 6, 0, 0).IsZero);
        Assert.False(new CornerRadii(0, 0, 6, 0).IsZero);
        Assert.False(new CornerRadii(0, 0, 0, 6).IsZero);
    }

    [Fact]
    public void DefaultSixMatchesSnowShotDefault()
    {
        // 源码默认 {6,6,6,6}：Records 里的「矩形」工具默认带 6px 圆角。
        var r = new CornerRadii(6, 6, 6, 6);
        Assert.Equal(6, r.TopLeft, 6);
        Assert.Equal(6, r.TopRight, 6);
        Assert.Equal(6, r.BottomRight, 6);
        Assert.Equal(6, r.BottomLeft, 6);
        Assert.False(r.IsZero);
    }

    [Fact]
    public void UniformSetsAllFourCorners()
    {
        var u = CornerRadii.Uniform(8);
        Assert.Equal(8, u.TopLeft, 6);
        Assert.Equal(8, u.TopRight, 6);
        Assert.Equal(8, u.BottomRight, 6);
        Assert.Equal(8, u.BottomLeft, 6);
        Assert.Equal(new CornerRadii(8, 8, 8, 8), u);
    }

    [Fact]
    public void UniformOfZeroIsZero()
    {
        Assert.True(CornerRadii.Uniform(0).IsZero);
    }

    [Fact]
    public void UniformOfNegativeCollapsesToZero()
    {
        // 负半径无意义：统一归 0，避免 WPF 拿到负数半径直接抛。
        Assert.True(CornerRadii.Uniform(-3).IsZero);
    }

    // ---------- 负值归零 ----------

    [Fact]
    public void NegativeCornersAreClampedToZero()
    {
        var r = new CornerRadii(-1, -2, -3, -4);
        Assert.Equal(0, r.TopLeft, 6);
        Assert.Equal(0, r.TopRight, 6);
        Assert.Equal(0, r.BottomRight, 6);
        Assert.Equal(0, r.BottomLeft, 6);
        Assert.True(r.IsZero);
    }

    [Fact]
    public void OnlyTheNegativeCornerIsClamped()
    {
        // 混合输入：正数不能被误伤，只有负的那个角被归 0。
        var r = new CornerRadii(-5, 4, -2, 9);
        Assert.Equal(0, r.TopLeft, 6);
        Assert.Equal(4, r.TopRight, 6);
        Assert.Equal(0, r.BottomRight, 6);
        Assert.Equal(9, r.BottomLeft, 6);
    }

    // ---------- ClampTo ----------

    [Fact]
    public void ClampToLeavesCornersUnderTheCapUntouched()
    {
        // 200x100 的上限是 min(200,100)/2 = 50，四角都远小于它，应原样保留。
        var clamped = new CornerRadii(6, 8, 10, 12).ClampTo(200, 100);
        Assert.Equal(new CornerRadii(6, 8, 10, 12), clamped);
    }

    [Fact]
    public void ClampToCapsEveryCornerAtHalfTheShortSide()
    {
        // 100x40 → 上限 20；四角都超限，全部压到 20。
        var clamped = new CornerRadii(30, 40, 50, 60).ClampTo(100, 40);
        Assert.Equal(20, clamped.TopLeft, 6);
        Assert.Equal(20, clamped.TopRight, 6);
        Assert.Equal(20, clamped.BottomRight, 6);
        Assert.Equal(20, clamped.BottomLeft, 6);
    }

    [Fact]
    public void ClampToClampsEachCornerIndependently()
    {
        // 上限 20：20 恰好不超（保留），21 超（压到 20），5 不动，0 不动。
        var clamped = new CornerRadii(20, 21, 5, 0).ClampTo(100, 40);
        Assert.Equal(20, clamped.TopLeft, 6);
        Assert.Equal(20, clamped.TopRight, 6);
        Assert.Equal(5, clamped.BottomRight, 6);
        Assert.Equal(0, clamped.BottomLeft, 6);
    }

    [Fact]
    public void ClampToZeroWidthReturnsZero()
    {
        // 宽为 0：任何圆角都会把矩形吃没，直接退化成直角。
        Assert.True(new CornerRadii(10, 10, 10, 10).ClampTo(0, 100).IsZero);
    }

    [Fact]
    public void ClampToZeroHeightReturnsZero()
    {
        Assert.True(new CornerRadii(10, 10, 10, 10).ClampTo(100, 0).IsZero);
    }

    [Fact]
    public void ClampToNegativeOrNaNSizeReturnsZero()
    {
        // 负尺寸和 NaN 都不是有效画布，不能算出负/NaN 的上限。
        Assert.True(new CornerRadii(10, 10, 10, 10).ClampTo(-100, 50).IsZero);
        Assert.True(new CornerRadii(10, 10, 10, 10).ClampTo(50, -100).IsZero);
        Assert.True(new CornerRadii(10, 10, 10, 10).ClampTo(double.NaN, 50).IsZero);
        Assert.True(new CornerRadii(10, 10, 10, 10).ClampTo(50, double.NaN).IsZero);
    }

    // ---------- Scale ----------

    [Fact]
    public void ScaleMultipliesEachCorner()
    {
        var scaled = new CornerRadii(2, 4, 6, 8).Scale(2);
        Assert.Equal(new CornerRadii(4, 8, 12, 16), scaled);
    }

    [Fact]
    public void ScaleByZeroCollapsesToZero()
    {
        Assert.True(new CornerRadii(6, 6, 6, 6).Scale(0).IsZero);
    }

    [Fact]
    public void ScaleByAFractionShrinksCorners()
    {
        var scaled = new CornerRadii(8, 8, 8, 8).Scale(0.5);
        Assert.Equal(4, scaled.TopLeft, 6);
        Assert.Equal(4, scaled.BottomLeft, 6);
    }

    [Fact]
    public void ScaleByNegativeCollapsesToZero()
    {
        // 负缩放等于镜像，半径会变负；按「负值归 0」的规则收成 0。
        Assert.True(new CornerRadii(6, 6, 6, 6).Scale(-1).IsZero);
    }

    [Fact]
    public void ScaleDoesNotMutateTheOriginal()
    {
        // record struct 是值类型，Scale 必须返回新值而不是改自身。
        var original = new CornerRadii(2, 4, 6, 8);
        _ = original.Scale(3);
        Assert.Equal(new CornerRadii(2, 4, 6, 8), original);
    }

    // ---------- 四角顺序 ----------

    [Fact]
    public void CornerOrderMatchesSnowShotFieldOrder()
    {
        // 顺序必须是 左上 → 右上 → 右下 → 左下，对齐源码 topLeft/topRight/bottomRight/bottomLeft。
        // 用四个互不相同的值，任何一处顺序写错都会被这条断言抓住。
        var r = new CornerRadii(1, 2, 3, 4);
        Assert.Equal(1, r.TopLeft, 6);
        Assert.Equal(2, r.TopRight, 6);
        Assert.Equal(3, r.BottomRight, 6);
        Assert.Equal(4, r.BottomLeft, 6);
    }

    [Fact]
    public void DistinctCornersSurviveClampAndScaleInTheirSlots()
    {
        // 顺序在变换之后也不能串位：1000x1000 上限 500，四个角都不超；
        // 再乘以 2，结果应是 2/4/6/8 各就各位。
        var r = new CornerRadii(1, 2, 3, 4).ClampTo(1000, 1000).Scale(2);
        Assert.Equal(2, r.TopLeft, 6);
        Assert.Equal(4, r.TopRight, 6);
        Assert.Equal(6, r.BottomRight, 6);
        Assert.Equal(8, r.BottomLeft, 6);
    }

    [Fact]
    public void EqualityIsByValue()
    {
        // 值语义：缓存/去重（例如「和上次一样就不重画」）依赖它。
        Assert.Equal(new CornerRadii(1, 2, 3, 4), new CornerRadii(1, 2, 3, 4));
        Assert.NotEqual(new CornerRadii(1, 2, 3, 4), new CornerRadii(1, 2, 4, 3));
    }
}

using Hangline.Core;
using Xunit;

/// <summary>
/// 箭头头型几何（v0.4.1 Task 11）。
///
/// 语义照 Snow Shot 的 <c>arrow.rs</c>：`size` 是头长、`angle` 是张角，
/// 头尖落在终点上，其余点由 **绕终点旋转** 的「肩点」得出。
///
/// 这里全部是纯逻辑（不碰 WPF），所以能在 Core 单测。
/// 简报给的 9 条在最前面，后面是我补的 6 条——只补强、不改简报的断言。
/// </summary>
public class ArrowheadGeometryTests
{
    // ================= 简报的 9 条 =================

    [Fact]
    public void ArrowheadTipLandsOnEndpoint()
    {
        var h = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Arrow, 16);
        Assert.Equal(3, h.Points.Count);
        Assert.Equal(100, h.Points[0].X, 3);
        Assert.Equal(0, h.Points[0].Y, 3);
        Assert.True(h.Filled);
    }

    [Fact]
    public void TriangleOutlineIsNotFilled()
    {
        var h = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.TriangleOutline, 16);
        Assert.False(h.Filled);
        Assert.Equal(3, h.Points.Count);
    }

    [Fact]
    public void BarIsTwoPointsAcrossTheAxis()
    {
        var h = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Bar, 16);
        Assert.Equal(2, h.Points.Count);
        Assert.False(h.Filled);
        // 水平主轴 → 横线应当是竖直的：两点 X 相同、Y 对称。
        Assert.Equal(h.Points[0].X, h.Points[1].X, 3);
        Assert.Equal(h.Points[0].Y, -h.Points[1].Y, 3);
    }

    [Fact]
    public void DiamondHasFourPointsAndIsFilled()
    {
        var h = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Diamond, 12);
        Assert.Equal(4, h.Points.Count);
        Assert.True(h.Filled);
        Assert.Equal(100, h.Points[0].X, 3);          // 尖端
        Assert.Equal(100 - 24, h.Points[2].X, 3);     // 后顶点 = endpoint - dir*size*2
    }

    [Fact]
    public void DotAndCircleAreCircles()
    {
        var dot = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Dot, 12);
        Assert.True(dot.IsCircle);
        Assert.Empty(dot.Points);
        Assert.True(dot.CircleDiameter > 0);

        var circle = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Circle, 12);
        Assert.True(circle.IsCircle);
    }

    [Fact]
    public void NoneProducesNothing()
    {
        Assert.Empty(ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.None, 16).Points);
    }

    [Fact]
    public void ZeroLengthArrowDoesNotProduceNaN()
    {
        var h = ArrowheadGeometry.Head(50, 50, 50, 50, ArrowheadKind.Arrow, 16);
        Assert.All(h.Points, p => Assert.False(double.IsNaN(p.X) || double.IsNaN(p.Y)));
    }

    [Fact]
    public void VerticalArrowPointsDownward()   // 主轴竖直：头尖在下方
    {
        var h = ArrowheadGeometry.Head(0, 0, 0, 100, ArrowheadKind.Arrow, 16);
        Assert.Equal(0, h.Points[0].X, 3);
        Assert.Equal(100, h.Points[0].Y, 3);
        Assert.True(h.Points[1].Y < 100);
        Assert.True(h.Points[2].Y < 100);
    }

    [Fact]
    public void HeadNeverExceedsHalfTheShaft()
    {
        // 主轴只有 10px，size 传 30 时必须被夹到 5，否则头比箭还长。
        var h = ArrowheadGeometry.Head(0, 0, 10, 0, ArrowheadKind.Arrow, 30);
        Assert.All(h.Points, p => Assert.True(Math.Abs(p.X - 10) <= 5.0001));
    }

    // ================= 我补的 6 条（区分力更强，防回归） =================

    [Fact]
    public void DefaultSizeForTriangleHeadsIsSixteen()
    {
        // size 传 0 时三角类用 BaseSize(25) * 0.64 = 16——这就是既有箭头用的那个长度。
        var h = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Arrow, 0);
        Assert.Equal(3, h.Points.Count);
        // 两个底点到终点的距离都必须是 16（旋转不改变到旋转中心的距离）。
        foreach (var p in new[] { h.Points[1], h.Points[2] })
        {
            var d = Math.Sqrt(Math.Pow(p.X - 100, 2) + Math.Pow(p.Y - 0, 2));
            Assert.Equal(16.0, d, 3);
        }
    }

    [Fact]
    public void BarSpansTwiceTheHeadSize()
    {
        // Bar 的两个端点到终点都是 minSize，所以整条横杠长 2*minSize。
        var h = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Bar, 16);
        var len = Math.Abs(h.Points[0].Y - h.Points[1].Y);
        Assert.Equal(32.0, len, 3);
    }

    [Fact]
    public void DiamondIsClampedToAQuarterOfTheShaft()
    {
        // 菱形用 len*0.25 做上限：40px 主轴 + size 12 → minSize = 10，
        // 后顶点落在 40 - 2*10 = 20 处（不是 40 - 24 = 16）。
        var h = ArrowheadGeometry.Head(0, 0, 40, 0, ArrowheadKind.Diamond, 12);
        Assert.Equal(20.0, h.Points[2].X, 3);
    }

    [Fact]
    public void CircleDiameterIsClampedToHalfTheShaft()
    {
        // 20px 主轴 + 直径 12 → 夹到 10，圆不会被画得比箭还长。
        var h = ArrowheadGeometry.Head(0, 0, 20, 0, ArrowheadKind.Circle, 12);
        Assert.True(h.IsCircle);
        Assert.Equal(10.0, h.CircleDiameter, 3);
    }

    [Fact]
    public void CircleKeepsAMinimumVisibleSize()
    {
        // 太小的圆看不见：圆类的下限 6px 生效（三角类不设下限）。
        var circle = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Circle, 2);
        Assert.Equal(6.0, circle.CircleDiameter, 3);

        var dot = ArrowheadGeometry.Head(0, 0, 100, 0, ArrowheadKind.Dot, 2);
        Assert.Equal(6.0, dot.CircleDiameter, 3);
    }

    [Fact]
    public void FormerPlaceholdersNowRenderTheirOwnGeometry()
    {
        // v0.5.0 起这 8 个头型**不再是占位**，各自画出真实几何。
        //
        // 这里替换掉旧的 PlaceholderKindsDegradeToArrow：那条断言描述的是 v0.4.1 的
        // 已知缺陷（占位头型一律退化成三角），v0.5.0 修掉它之后旧断言就不再成立。
        // 保留的核心不变量是「不画空几何」——那会让用户以为箭头消失了。
        foreach (var kind in new[]
                 {
                     ArrowheadKind.CircleOutline, ArrowheadKind.DiamondOutline,
                     ArrowheadKind.Square, ArrowheadKind.CrowfootArrow,
                     ArrowheadKind.CrowfootBar, ArrowheadKind.CrowfootCircle,
                     ArrowheadKind.IndentedTriangle, ArrowheadKind.InvertedTriangle,
                 })
        {
            var h = ArrowheadGeometry.Head(0, 0, 100, 0, kind, 16);

            // 圆类没有 Points（用 CircleDiameter 表达），其余必须有多边形/折线点
            var hasGeometry = h.Points.Count > 0 || h.IsCircle;
            Assert.True(hasGeometry, $"{kind} 不应画出空几何");
        }
    }

    [Fact]
    public void UndefinedKindStillDegradesToArrow()
    {
        // 真正的脏数据（越界数值）仍然要退化，不能让编辑器崩掉
        var h = ArrowheadGeometry.Head(0, 0, 100, 0, (ArrowheadKind)999, 16);

        Assert.Equal(3, h.Points.Count);
        Assert.True(h.Filled);
        Assert.Equal(100, h.Points[0].X, 3);
    }

    [Fact]
    public void RotateKeepsDistanceToThePivot()
    {
        var p = new Vec2(100, 0);
        var q = ArrowheadGeometry.Rotate(p, new Vec2(50, 0), 37.0);
        var before = Math.Sqrt(Math.Pow(100 - 50, 2) + 0);
        var after = Math.Sqrt(Math.Pow(q.X - 50, 2) + Math.Pow(q.Y - 0, 2));
        Assert.Equal(before, after, 6);
        // 逆时针（数学正方向）旋转 37° → y 为正。
        Assert.True(q.Y > 0);
    }
}

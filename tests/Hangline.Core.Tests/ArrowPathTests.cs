using Hangline.Core;
using Xunit;

/// <summary>
/// 箭头「形态」（<see cref="ArrowType"/>）与箭杆「粗细样式」（<see cref="ArrowShaftType"/>）
/// 的纯几何测试，外加 v0.5.0 阶段一补齐的 8 个箭头头型。
///
/// 全部是纯逻辑（不碰 WPF），所以能在 Core 单测。
/// 固定的测试基线：水平箭头 <c>(0,0) → (100,0)</c>，头长 16。
/// 之所以固定成水平，是为了让「横向半宽」直接读 Y、 「沿轴回退」直接读 X，断言不用解方程。
/// </summary>
public class ArrowPathTests
{
    // ======================= 共用基线 =======================

    private const double TipX = 100;
    private const double TipY = 0;
    private const double HeadSize = 16;

    /// <summary>所有「v0.4.1 时是占位、v0.5.0 补成真实现」的头型。</summary>
    private static readonly ArrowheadKind[] FormerPlaceholders =
    {
        ArrowheadKind.CircleOutline, ArrowheadKind.DiamondOutline,
        ArrowheadKind.Square, ArrowheadKind.CrowfootArrow,
        ArrowheadKind.CrowfootMany, ArrowheadKind.CrowfootBar,
        ArrowheadKind.CrowfootCircle,
        ArrowheadKind.IndentedTriangle, ArrowheadKind.InvertedTriangle,
    };

    private static ArrowheadShape Head(ArrowheadKind kind) =>
        ArrowheadGeometry.Head(0, 0, TipX, TipY, kind, HeadSize);

    private static double Dist(Vec2 a, Vec2 b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>开放折线的线段数 = 点数 - 1。</summary>
    private static int Lines(ArrowheadShape shape) => shape.Points.Count - 1;

    // ======================= 任务 A：8 个新头型 =======================

    [Fact]
    public void CircleOutlineIsAnUnfilledCirclePolygon()
    {
        var h = Head(ArrowheadKind.CircleOutline);

        // 空心圆必须是「多边形近似 + 不填充」，而不是 IsCircle——
        // 渲染层的 IsCircle 分支只会画实心椭圆，表达不了「描边不填充」。
        Assert.False(h.Filled);
        Assert.False(h.IsCircle);
        Assert.Equal(24, h.Points.Count);

        // 圆心在终点，半径 = 头长的一半。
        foreach (var p in h.Points)
        {
            Assert.Equal(HeadSize / 2, Dist(p, new Vec2(TipX, TipY)), 3);
        }
    }

    [Fact]
    public void DiamondOutlineMatchesDiamondButIsNotFilled()
    {
        var solid = Head(ArrowheadKind.Diamond);
        var outline = Head(ArrowheadKind.DiamondOutline);

        Assert.False(outline.Filled);
        Assert.True(solid.Filled);
        Assert.Equal(4, outline.Points.Count);

        // 几何必须与实心菱形完全一致：切换只该改「填不填」，形状不能跳。
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(solid.Points[i].X, outline.Points[i].X, 6);
            Assert.Equal(solid.Points[i].Y, outline.Points[i].Y, 6);
        }

        // 尖端在终点，后顶点回退 2 个头长。
        Assert.Equal(TipX, outline.Points[0].X, 3);
        Assert.Equal(TipX - HeadSize * 2, outline.Points[2].X, 3);
    }

    [Fact]
    public void SquareIsAFilledAxisAlignedBoxEndingAtTheTip()
    {
        var h = Head(ArrowheadKind.Square);

        Assert.True(h.Filled);
        Assert.Equal(4, h.Points.Count);

        // 前边过终点、后边落在肩点上（回退一个头长）。
        Assert.Equal(TipX, h.Points[2].X, 3);
        Assert.Equal(TipX, h.Points[3].X, 3);
        Assert.Equal(TipX - HeadSize, h.Points[0].X, 3);
        Assert.Equal(TipX - HeadSize, h.Points[1].X, 3);

        // 边长 = 头长，且关于主轴上下对称。
        Assert.Equal(HeadSize, Math.Abs(h.Points[1].Y - h.Points[0].Y), 3);
        Assert.Equal(h.Points[0].Y, -h.Points[1].Y, 3);
        Assert.Equal(h.Points[2].Y, -h.Points[3].Y, 3);
    }

    [Fact]
    public void IndentedTriangleHasAConcaveTip()
    {
        var h = Head(ArrowheadKind.IndentedTriangle);

        Assert.True(h.Filled);
        Assert.Equal(5, h.Points.Count);

        // 最前的两个「爪」落在终点所在的轴位置上。
        Assert.Equal(TipX, h.Points[1].X, 3);
        Assert.Equal(TipX, h.Points[3].X, 3);
        Assert.Equal(TipX, h.Points.Max(p => p.X), 3);

        // 凹点在两个爪之后、主轴正中：这就是「尖端内凹」。
        var concave = h.Points[2];
        Assert.True(concave.X < TipX - 1, "凹点必须退到尖端之后");
        Assert.Equal(TipX - HeadSize * 0.4, concave.X, 3);
        Assert.Equal(0, concave.Y, 3);

        // 两个爪关于主轴对称，且比凹点更早「张开」。
        Assert.Equal(h.Points[1].Y, -h.Points[3].Y, 3);
        Assert.Equal(h.Points[0].Y, -h.Points[4].Y, 3);
    }

    [Fact]
    public void InvertedTriangleHasItsBaseAtTheTip()
    {
        var h = Head(ArrowheadKind.InvertedTriangle);

        Assert.True(h.Filled);
        Assert.Equal(3, h.Points.Count);

        // 底边两点都在终点处（垂直于主轴），尖角朝后——这才叫「倒三角」。
        Assert.Equal(TipX, h.Points[0].X, 3);
        Assert.Equal(TipX, h.Points[1].X, 3);
        Assert.Equal(TipX - HeadSize, h.Points[2].X, 3);
        Assert.Equal(0, h.Points[2].Y, 3);

        // 关键区别：没有任何顶点落在「正尖端」(100,0) 上，所以它不可能被误认成 Arrow。
        Assert.DoesNotContain(h.Points,
            p => Math.Abs(p.X - TipX) < 1e-6 && Math.Abs(p.Y) < 1e-6);
    }

    [Fact]
    public void CrowfootOneIsASingleOpenLine()
    {
        var h = Head(ArrowheadKind.CrowfootOne);

        Assert.False(h.Filled);
        Assert.True(h.IsOpen, "鱼尾是多段开放折线，不能当闭合多边形描边");
        Assert.Equal(2, h.Points.Count);
        Assert.Equal(1, Lines(h));

        // 起点就是尖端，另一头向后方斜着发散。
        Assert.Equal(TipX, h.Points[0].X, 3);
        Assert.Equal(0, h.Points[0].Y, 3);
        Assert.True(h.Points[1].X < TipX, "斜线必须往起点方向发散");
        Assert.True(h.Points[1].Y > 0, "单线鱼尾取上侧");
    }

    [Fact]
    public void CrowfootManyHasMoreLinesThanCrowfootOne()
    {
        var one = Head(ArrowheadKind.CrowfootOne);
        var many = Head(ArrowheadKind.CrowfootMany);

        Assert.False(many.Filled);
        Assert.True(many.IsOpen);
        Assert.Equal(5, many.Points.Count);

        // 需求和验收的核心断言：多线鱼尾的线段数必须严格多于单线鱼尾。
        // 5 点的开放折线画出 4 段：两条斜线 + 一条被折返重复的斜线 + 一条中心线，
        // 视觉上正好是「中心 + 两条斜线」三条线。
        Assert.True(Lines(many) > Lines(one),
            "CrowfootMany 的线条数必须多于 CrowfootOne");

        // 中心线沿主轴回退一个头长。
        Assert.Equal(TipX - HeadSize, many.Points[4].X, 3);
        Assert.Equal(0, many.Points[4].Y, 3);

        // 两条斜线关于主轴对称。
        Assert.Equal(many.Points[0].Y, -many.Points[2].Y, 3);
    }

    [Fact]
    public void CrowfootBarAddsACrossBarAcrossTheTwoLegs()
    {
        var h = Head(ArrowheadKind.CrowfootBar);

        Assert.False(h.Filled);
        Assert.True(h.IsOpen);
        Assert.Equal(4, h.Points.Count);

        // 最后一笔回到第一条斜线的外端 = 横杠。
        Assert.Equal(h.Points[0].X, h.Points[3].X, 3);
        Assert.Equal(h.Points[0].Y, h.Points[3].Y, 3);

        // 横杠恰好连接两个斜线外端。
        Assert.Equal(Dist(h.Points[0], h.Points[2]),
            Dist(h.Points[2], h.Points[3]), 3);
    }

    [Fact]
    public void CrowfootCircleCarriesBothAFishTailAndACircle()
    {
        var h = Head(ArrowheadKind.CrowfootCircle);

        Assert.True(h.IsCircle, "鱼尾 + 圆：圆由 IsCircle/CircleDiameter 表达");
        Assert.True(h.CircleDiameter > 0);
        Assert.True(h.IsOpen);
        Assert.Equal(3, h.Points.Count);          // 鱼尾本身仍在

        // 鱼尾与单线/多线鱼尾同源：两条斜线关于主轴对称。
        Assert.Equal(h.Points[0].Y, -h.Points[2].Y, 3);
        Assert.Equal(TipX, h.Points[1].X, 3);
    }

    [Fact]
    public void FormerPlaceholdersNoLongerCollapseIntoTheArrowTriangle()
    {
        var arrow = Head(ArrowheadKind.Arrow);

        foreach (var kind in FormerPlaceholders)
        {
            var h = Head(kind);
            Assert.NotEmpty(h.Points);

            var looksLikeArrow =
                h.Points.Count == arrow.Points.Count &&
                h.Filled == arrow.Filled &&
                !h.IsOpen &&
                Math.Abs(h.Points[0].X - arrow.Points[0].X) < 1e-6 &&
                Math.Abs(h.Points[0].Y - arrow.Points[0].Y) < 1e-6;

            Assert.False(looksLikeArrow, $"{kind} 仍然退化成了 Arrow 三角");
        }
    }

    [Fact]
    public void EveryKindSurvivesAZeroLengthArrow()
    {
        // 零长度箭头绝不允许算出 NaN：16 种头型逐个过一遍。
        foreach (var kind in Enum.GetValues<ArrowheadKind>())
        {
            var h = ArrowheadGeometry.Head(50, 50, 50, 50, kind, HeadSize);
            Assert.All(h.Points,
                p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y),
                    $"{kind} 在零长度箭头上算出了 NaN/Inf"));
            Assert.True(double.IsFinite(h.CircleDiameter));
        }
    }

    [Fact]
    public void NormalizeKeepsEveryRealKindAndFallsBackForUnknownValues()
    {
        foreach (var kind in Enum.GetValues<ArrowheadKind>())
        {
            Assert.Equal(kind, ArrowheadGeometry.Normalize(kind));
        }

        // 未定义值（脏数据 / 未来的新头型）仍然退化成 Arrow，不抛异常。
        Assert.Equal(ArrowheadKind.Arrow,
            ArrowheadGeometry.Normalize((ArrowheadKind)999));
    }

    [Fact]
    public void MaxSizeRatioKeepsTheDiamondFamilyAtAQuarter()
    {
        // 菱形有两个头长那么长，所以上限只有主轴的四分之一；其余都是二分之一。
        Assert.Equal(0.25, ArrowheadGeometry.MaxSizeRatio(ArrowheadKind.Diamond), 6);
        Assert.Equal(0.25, ArrowheadGeometry.MaxSizeRatio(ArrowheadKind.DiamondOutline), 6);
        Assert.Equal(0.5, ArrowheadGeometry.MaxSizeRatio(ArrowheadKind.Arrow), 6);
        Assert.Equal(0.5, ArrowheadGeometry.MaxSizeRatio(ArrowheadKind.Square), 6);
    }

    // ======================= 任务 B：ArrowType =======================

    [Fact]
    public void StraightShaftIsJustTheTwoEndpoints()
    {
        var pts = ArrowPath.Shaft(new Vec2(0, 0), new Vec2(100, 0), ArrowType.Straight);

        Assert.Equal(2, pts.Count);
        Assert.Equal(new Vec2(0, 0), pts[0]);
        Assert.Equal(new Vec2(100, 0), pts[1]);
    }

    [Fact]
    public void CurveShaftStartsAndEndsExactlyOnTheEndpoints()
    {
        var start = new Vec2(0, 0);
        var end = new Vec2(100, 0);
        var pts = ArrowPath.Shaft(start, end, ArrowType.Curve, 24);

        Assert.Equal(24, pts.Count);
        Assert.Equal(start, pts[0]);
        Assert.Equal(end, pts[^1]);
    }

    [Fact]
    public void CurveShaftBulgesByTwentyPercentOfTheChord()
    {
        // 25 个采样点 → 下标 12 正好是 t = 0.5。
        // 二次贝塞尔在中点的偏移 = 2·0.5·0.5·控制点偏移 = 控制点偏移的一半。
        // 弦长 100 → 控制点偏移 20 → 中点 Y = 10。
        var pts = ArrowPath.Shaft(new Vec2(0, 0), new Vec2(100, 0), ArrowType.Curve, 25);

        Assert.Equal(25, pts.Count);
        Assert.Equal(50.0, pts[12].X, 3);
        Assert.Equal(10.0, pts[12].Y, 3);
    }

    [Fact]
    public void CurveShaftBendsTowardsTheNormalOfTheChord()
    {
        // 竖直向下的主轴：法向 (-dy, dx)/len = (-1, 0) → 曲线往左弯。
        var pts = ArrowPath.Shaft(new Vec2(0, 0), new Vec2(0, 100), ArrowType.Curve, 25);
        Assert.True(pts[12].X < 0, "控制点在弦的逆时针法向一侧");
        Assert.Equal(-10.0, pts[12].X, 3);
    }

    [Fact]
    public void CurveSamplesIsClampedToAMinimumOfTwo()
    {
        var start = new Vec2(0, 0);
        var end = new Vec2(100, 0);

        foreach (var samples in new[] { 0, 1, -5 })
        {
            var pts = ArrowPath.Shaft(start, end, ArrowType.Curve, samples);
            Assert.Equal(2, pts.Count);
            Assert.Equal(start, pts[0]);
            Assert.Equal(end, pts[1]);
        }
    }

    [Fact]
    public void ElbowShaftTurnsAtEightyPercentAlongX()
    {
        // X 是主方向 → 先沿 X 走到 80%，再折向终点。
        var pts = ArrowPath.Shaft(new Vec2(0, 0), new Vec2(100, 40), ArrowType.Elbow);

        Assert.Equal(3, pts.Count);
        Assert.Equal(new Vec2(0, 0), pts[0]);
        Assert.Equal(80.0, pts[1].X, 3);
        Assert.Equal(0.0, pts[1].Y, 3);          // 第一段只有 X 位移
        Assert.Equal(new Vec2(100, 40), pts[2]);
    }

    [Fact]
    public void ElbowShaftTurnsAlongYWhenYDominates()
    {
        var pts = ArrowPath.Shaft(new Vec2(0, 0), new Vec2(40, 100), ArrowType.Elbow);

        Assert.Equal(3, pts.Count);
        Assert.Equal(0.0, pts[1].X, 3);
        Assert.Equal(80.0, pts[1].Y, 3);          // 第一段只有 Y 位移
        Assert.Equal(new Vec2(40, 100), pts[2]);
    }

    [Fact]
    public void DegenerateShaftsDoNotProduceNaN()
    {
        var p = new Vec2(50, 50);
        foreach (var type in Enum.GetValues<ArrowType>())
        {
            var pts = ArrowPath.Shaft(p, p, type, 8);
            Assert.All(pts,
                q => Assert.True(double.IsFinite(q.X) && double.IsFinite(q.Y),
                    $"{type} 在零长度箭杆上算出了 NaN/Inf"));
        }
    }

    // ======================= 任务 C：ArrowShaftType =======================

    [Fact]
    public void PlainShaftKeepsAConstantWidth()
    {
        var center = new[] { new Vec2(0, 0), new Vec2(100, 0) };
        var outline = ArrowShaft.Outline(center, 10, ArrowShaftType.Plain);

        // 2 个中心点 → 4 个边界点（左侧正序 + 右侧倒序）。
        Assert.Equal(4, outline.Count);

        // 处处半宽都是 5：起点宽 == 终点宽。
        Assert.Equal(5.0, outline[0].Y, 3);
        Assert.Equal(5.0, outline[1].Y, 3);
        Assert.Equal(-5.0, outline[2].Y, 3);
        Assert.Equal(-5.0, outline[3].Y, 3);
        Assert.Equal(10.0, outline[0].Y - outline[3].Y, 3);   // 起点宽
        Assert.Equal(10.0, outline[1].Y - outline[2].Y, 3);   // 终点宽
    }

    [Fact]
    public void TaperedShaftNarrowsTowardsTheEnd()
    {
        var center = new[] { new Vec2(0, 0), new Vec2(100, 0) };
        var outline = ArrowShaft.Outline(center, 10, ArrowShaftType.Tapered, 0.35);

        var startWidth = outline[0].Y - outline[3].Y;
        var endWidth = outline[1].Y - outline[2].Y;

        Assert.Equal(10.0, startWidth, 3);            // 起点宽 = strokeWidth
        Assert.Equal(3.5, endWidth, 3);               // 终点宽 = strokeWidth * ratio
        Assert.True(startWidth > endWidth, "渐细箭杆必须起点宽、终点窄");
    }

    [Fact]
    public void TaperRatioIsClampedToTheAllowedRange()
    {
        var center = new[] { new Vec2(0, 0), new Vec2(100, 0) };

        var floor = ArrowShaft.Outline(center, 10, ArrowShaftType.Tapered, 0.0);
        Assert.Equal(0.5, floor[1].Y - floor[2].Y, 3);      // 夹到 0.05 → 10*0.05

        var ceiling = ArrowShaft.Outline(center, 10, ArrowShaftType.Tapered, 99.0);
        Assert.Equal(10.0, ceiling[1].Y - ceiling[2].Y, 3); // 夹到 1.0 → 等宽
    }

    [Fact]
    public void ShaftOutlineNeedsAtLeastTwoCentrePoints()
    {
        Assert.Empty(ArrowShaft.Outline(Array.Empty<Vec2>(), 10, ArrowShaftType.Plain));
        Assert.Empty(ArrowShaft.Outline(new[] { new Vec2(1, 1) }, 10, ArrowShaftType.Plain));
        Assert.Empty(ArrowShaft.Outline(
            new[] { new Vec2(0, 0), new Vec2(100, 0) }, 0, ArrowShaftType.Plain));
    }

    [Fact]
    public void ShaftOutlineSupportsAPolyline()
    {
        var center = new[] { new Vec2(0, 0), new Vec2(50, 20), new Vec2(100, 0) };
        var outline = ArrowShaft.Outline(center, 10, ArrowShaftType.Plain, 1.0);

        Assert.Equal(6, outline.Count);

        // 每个中心点到它的两侧边界点距离都等于半宽（折线拐点也一样）。
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(5.0, Dist(center[i], outline[i]), 3);
            Assert.Equal(5.0, Dist(center[i], outline[5 - i]), 3);
        }
    }

    [Fact]
    public void ShaftOutlineHandlesDuplicatePointsWithoutNaN()
    {
        // 重复点会让切向退化；兜底方向必须存在，不能除零。
        var center = new[] { new Vec2(0, 0), new Vec2(0, 0), new Vec2(100, 0) };
        var outline = ArrowShaft.Outline(center, 10, ArrowShaftType.Plain);

        Assert.Equal(6, outline.Count);
        Assert.All(outline, p =>
            Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    }
}

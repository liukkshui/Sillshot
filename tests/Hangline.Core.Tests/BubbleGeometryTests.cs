using Hangline.Core;
using Xunit;

/// <summary>
/// 对话气泡尾巴几何（v0.4.1 Task 8）。
///
/// 主体是椭圆，尾巴是一个**三点三角形**：主体底缘左侧点、底缘右侧点、尾巴尖。
/// 纯逻辑、不碰 WPF，因此尾巴是否自洽可以在这里钉死，而不是在 UI 里靠肉眼看。
/// </summary>
public class BubbleGeometryTests
{
    [Fact]
    public void TailHasThreePointsIncludingTheTip()
    {
        var body = new Box(0, 0, 200, 80);
        var tip = new Vec2(100, 140);
        var tail = BubbleGeometry.Tail(body, tip);

        Assert.Equal(3, tail.Count);

        // 尾巴尖必须就是传进来的那个点（UI 拖动时靠它定位，不能偷偷挪）。
        Assert.Contains(tail, p => Math.Abs(p.X - tip.X) < 1e-6 && Math.Abs(p.Y - tip.Y) < 1e-6);
    }

    [Fact]
    public void TailTipIsBelowTheBodyAndInsideItsHorizontalSpan()
    {
        var body = new Box(0, 0, 200, 80);
        var tip = new Vec2(100, 140);
        var tail = BubbleGeometry.Tail(body, tip);

        // 尾巴尖必须在主体下方：y 大于主体底缘 y，否则尾巴会插进气泡里。
        Assert.True(tip.Y > body.Bottom,
            $"尾巴尖 y={tip.Y} 应低于主体底缘 y={body.Bottom}");

        // 尾巴尖的横向位置必须落在主体横向范围内，否则尾巴从气泡侧面飘出去。
        Assert.True(tip.X >= body.X && tip.X <= body.Right,
            $"尾巴尖 x={tip.X} 应落在主体横向范围 [{body.X}, {body.Right}]");

        // 三个点两两不共线：面积不为 0，否则退化成一条线，画出来是个"零厚度"三角。
        var (a, b, c) = (tail[0], tail[1], tail[2]);
        var area = Math.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2;
        Assert.True(area > 0,
            $"尾巴三点共线（面积 {area}），画出来没有厚度");

        // 两个底点都在主体底缘附近（贴在椭圆内侧），否则尾巴与主体断开。
        Assert.All(new[] { tail[0], tail[1] }, p =>
            Assert.True(p.Y <= body.Bottom && p.Y >= body.Bottom - body.Height / 2,
                $"底点 y={p.Y} 应贴着主体底缘，落在 [{body.Bottom - body.Height / 2}, {body.Bottom}]"));
    }

    [Fact]
    public void TailDegenerateBodyIsSafe()
    {
        // 退化主体（宽或高为 0）不产生尾巴，也绝不返回 NaN 坐标。
        Assert.Empty(BubbleGeometry.Tail(new Box(0, 0, 0, 80), new Vec2(10, 100)));
        Assert.Empty(BubbleGeometry.Tail(new Box(0, 0, 100, 0), new Vec2(10, 100)));
        Assert.Empty(BubbleGeometry.Tail(new Box(0, 0, double.NaN, 80), new Vec2(10, 100)));
    }
}

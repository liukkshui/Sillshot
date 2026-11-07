using Hangline.Core;
using Xunit;

/// <summary>
/// 形状几何（v0.4.1 Task 4）：矩形 / 椭圆 / 菱形 / 思考气泡。
/// 全部是纯逻辑，不碰 WPF，因此可在 Core 里单测；编辑器 UI 层只负责把结果画出来。
/// </summary>
public class ShapeGeometryTests
{
    // ---------- 菱形 ----------

    [Fact]
    public void DiamondHitsAllFourEdgeMidpoints()
    {
        var d = ShapeGeometry.Diamond(0, 0, 100, 50);   // x,y,w,h
        Assert.Equal(4, d.Count);
        Assert.Contains(d, p => Math.Abs(p.X - 50) < 0.01 && Math.Abs(p.Y - 0) < 0.01);    // 上
        Assert.Contains(d, p => Math.Abs(p.X - 100) < 0.01 && Math.Abs(p.Y - 25) < 0.01);  // 右
        Assert.Contains(d, p => Math.Abs(p.X - 50) < 0.01 && Math.Abs(p.Y - 50) < 0.01);   // 下
        Assert.Contains(d, p => Math.Abs(p.X - 0) < 0.01 && Math.Abs(p.Y - 25) < 0.01);    // 左
    }

    [Fact]
    public void DiamondVerticesAreInTopRightBottomLeftOrder()
    {
        // 顺序必须是「上 → 右 → 下 → 左」，否则画出来的多边形会自交（蝴蝶结）。
        var d = ShapeGeometry.Diamond(10, 20, 100, 50);
        Assert.Equal(60, d[0].X, 6);    // 上：x+w/2, y
        Assert.Equal(20, d[0].Y, 6);
        Assert.Equal(110, d[1].X, 6);   // 右：x+w, y+h/2
        Assert.Equal(45, d[1].Y, 6);
        Assert.Equal(60, d[2].X, 6);    // 下：x+w/2, y+h
        Assert.Equal(70, d[2].Y, 6);
        Assert.Equal(10, d[3].X, 6);    // 左：x, y+h/2
        Assert.Equal(45, d[3].Y, 6);
    }

    [Fact]
    public void DiamondKeepsTheGivenRectCenter()
    {
        // 四个顶点的重心必须落在矩形中心上，否则形状会整体偏移。
        var d = ShapeGeometry.Diamond(10, 20, 100, 50);
        var cx = d.Average(p => p.X);
        var cy = d.Average(p => p.Y);
        Assert.Equal(60, cx, 6);
        Assert.Equal(45, cy, 6);
    }

    // ---------- 退化输入 ----------

    [Fact]
    public void DegenerateRectsAreSafe()
    {
        Assert.Empty(ShapeGeometry.Diamond(0, 0, 0, 0));
        Assert.Empty(ShapeGeometry.Diamond(0, 0, -10, 5));    // 负宽
        Assert.Empty(ShapeGeometry.Diamond(0, 0, 10, -5));    // 负高
        Assert.Empty(ShapeGeometry.Diamond(0, 0, double.NaN, 5));
    }

    [Fact]
    public void EllipseBoundsIsClampedButNonNegative()
    {
        var ok = ShapeGeometry.EllipseBounds(10, 20, 100, 50);
        Assert.Equal(10, ok.X, 3);
        Assert.Equal(20, ok.Y, 3);
        Assert.Equal(100, ok.Width, 3);
        Assert.Equal(50, ok.Height, 3);

        // 负尺寸收成 0（而不是保留负数，否则下面几何会画反向矩形）。
        var bad = ShapeGeometry.EllipseBounds(10, 20, -100, -50);
        Assert.Equal(0, bad.Width, 3);
        Assert.Equal(0, bad.Height, 3);
        Assert.False(double.IsNaN(bad.Width));
    }

    // ---------- 思考气泡 ----------

    [Fact]
    public void ThoughtBubbleHasEllipseAndTail()
    {
        var b = ShapeGeometry.ThoughtBubble(0, 0, 200, 100);
        Assert.Equal(200, b.Ellipse.Width, 3);
        // 注意：简报原文这里写 `Assert.Equal(100, b.Ellipse.Height)`，
        // 但简报自己的实现是 `bodyH = max(1, h*0.75)` = 75 —— 原测试与实现自相矛盾。
        // 以实现（主体占上方 75%、留 25% 给尾巴）为准，改断言 75。
        Assert.Equal(75, b.Ellipse.Height, 3);
        Assert.True(b.Tail.Count >= 2, $"尾巴至少 2 个点，实际 {b.Tail.Count}");
        // 尾部点必须都带有限坐标（NaN 会让 WPF 的 Polygon.Points.Add 抛异常）。
        Assert.All(b.Tail, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    }

    [Fact]
    public void ThoughtBubbleBodyIsThreeQuartersOfTheHeight()
    {
        // 主体椭圆只占上方 75%，剩下 25% 的高度留给人尾巴，否则尾巴会压在椭圆里。
        var b = ShapeGeometry.ThoughtBubble(0, 0, 200, 100);
        Assert.Equal(75, b.Ellipse.Height, 3);
        Assert.Equal(0, b.Ellipse.Y, 3);
        Assert.Equal(0, b.Ellipse.X, 3);
    }

    [Fact]
    public void ThoughtBubbleTailReachesBelowTheBody()
    {
        // 强断言（替换简报里那句恒真的 `p.Y > 60 || p.Y > 0`）：
        // 尾巴最低点必须真的低于椭圆底缘，且尾巴整体不越出给定矩形下边界。
        var b = ShapeGeometry.ThoughtBubble(0, 0, 200, 100);
        var bodyBottom = b.Ellipse.Y + b.Ellipse.Height;   // 75
        var lowestTail = b.Tail.Max(p => p.Y);

        Assert.True(lowestTail > bodyBottom,
            $"尾巴最低点 {lowestTail} 应在椭圆底缘 {bodyBottom} 之下，否则看起来不是气泡尾巴");
        Assert.True(lowestTail <= 100,
            $"尾巴最低点 {lowestTail} 不应越出给定矩形下边界 100");

        // 尾巴起点应贴在椭圆内部（贴着底缘往上一点），保证与主体连成一体。
        Assert.True(b.Tail[0].Y < bodyBottom,
            $"尾巴首点 {b.Tail[0].Y} 应贴在椭圆内（< {bodyBottom}），否则与主体断开");
        // 尾巴所有点都必须落在给定矩形内（横向 + 纵向），不能画到气泡外。
        Assert.All(b.Tail, p =>
        {
            Assert.True(p.X >= 0 && p.X <= 200, $"尾巴点 X={p.X} 越出矩形 [0,200]");
            Assert.True(p.Y >= 0 && p.Y <= 100, $"尾巴点 Y={p.Y} 越出矩形 [0,100]");
        });
    }

    [Fact]
    public void ThoughtBubbleDegenerateHeightStaysSafe()
    {
        // 高为 0 时主体高度保底 1（不是 NaN/负数），也不应抛异常。
        var b = ShapeGeometry.ThoughtBubble(0, 0, 200, 0);
        Assert.True(b.Ellipse.Height >= 1);
        Assert.False(double.IsNaN(b.Ellipse.Height));
        Assert.All(b.Tail, p => Assert.False(double.IsNaN(p.X) || double.IsNaN(p.Y)));
    }
}

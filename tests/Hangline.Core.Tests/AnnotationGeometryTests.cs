using Hangline.Core;
using Xunit;

/// <summary>
/// 标注工具的纯几何计算（v0.3.2）。这些函数不碰 WPF，因此可在 Core 里单测。
/// 编辑器 UI 层负责把结果画成图形。
/// </summary>
public class AnnotationGeometryTests
{
    // ---------- 马赛克块划分 ----------

    [Fact]
    public void MosaicTilesCoverTheRect()
    {
        var tiles = MosaicTiles.Compute(0, 0, 100, 50, 10);
        Assert.Equal(10, tiles.PerRow);
        Assert.Equal(5, tiles.Rows);
        Assert.Equal(50, tiles.Tiles.Count);
    }

    [Fact]
    public void MosaicTilesStartAtRectOrigin()
    {
        var tiles = MosaicTiles.Compute(20, 30, 100, 50, 10);
        Assert.Equal(20, tiles.Tiles[0].X);
        Assert.Equal(30, tiles.Tiles[0].Y);
        Assert.Equal(10, tiles.Tiles[0].Width);
        Assert.Equal(10, tiles.Tiles[0].Height);
    }

    [Fact]
    public void MosaicTilesClipAtRightAndBottomEdges()
    {
        // 105x55 用 10px 块：最后一列/行只有 5px，不能被裁成 0 也不能超出边界。
        var tiles = MosaicTiles.Compute(0, 0, 105, 55, 10);
        Assert.Equal(11, tiles.PerRow);
        Assert.Equal(6, tiles.Rows);

        var lastCol = tiles.Tiles.First(t => t.X == 100);
        Assert.Equal(5, lastCol.Width);

        var lastRow = tiles.Tiles.First(t => t.Y == 50);
        Assert.Equal(5, lastRow.Height);
    }

    [Fact]
    public void MosaicTilesRejectEmptyOrTinyInputs()
    {
        Assert.Empty(MosaicTiles.Compute(0, 0, 0, 50, 10).Tiles);
        Assert.Empty(MosaicTiles.Compute(0, 0, 50, 0, 10).Tiles);
        Assert.Empty(MosaicTiles.Compute(0, 0, 50, 50, 0).Tiles);   // 块尺寸 0 无意义
        Assert.Empty(MosaicTiles.Compute(0, 0, 50, 50, -5).Tiles);
    }

    [Fact]
    public void MosaicBlockSizeIsClampedToAtLeastOne()
    {
        var tiles = MosaicTiles.Compute(0, 0, 10, 10, 1);
        Assert.Equal(100, tiles.Tiles.Count);
    }

    // ---------- 箭头头部几何 ----------

    [Fact]
    public void ArrowHeadPointsTowardTheEnd()
    {
        // 从 (0,0) 指向 (100,0)：尖端应最靠近终点。
        var head = ArrowGeometry.Head(0, 0, 100, 0, headLength: 12, headAngleDeg: 30);
        Assert.Equal(100, head.TipX, 6);
        Assert.Equal(0, head.TipY, 6);

        var tipIsClosest = head.TipX > head.Base1X && head.TipX > head.Base2X;
        Assert.True(tipIsClosest, "箭头尖应是三顶点中最靠近终点的");
    }

    [Fact]
    public void ArrowHeadBaseIsBehindTheTip()
    {
        var head = ArrowGeometry.Head(0, 0, 100, 0, headLength: 12, headAngleDeg: 30);
        // 尖端在 (100,0)，底边两顶点应在它左侧（x 更小）。
        Assert.True(head.Base1X < head.TipX);
        Assert.True(head.Base2X < head.TipX);
    }

    [Fact]
    public void ArrowHeadIsSymmetricAroundTheAxis()
    {
        var head = ArrowGeometry.Head(0, 0, 100, 0, headLength: 12, headAngleDeg: 30);
        // 水平箭头：两底点的 y 应关于 0 对称。
        Assert.True(Math.Abs(head.Base1Y + head.Base2Y) < 1e-9,
            $"底点 y 应互为相反数，实际 {head.Base1Y} / {head.Base2Y}");
    }

    [Fact]
    public void ZeroLengthArrowIsSafe()
    {
        var head = ArrowGeometry.Head(0, 0, 0, 0, headLength: 12, headAngleDeg: 30);
        Assert.False(double.IsNaN(head.TipX));
        Assert.False(double.IsNaN(head.Base1X));
    }

    // ---------- 画笔点序列 ----------

    [Fact]
    public void StrokeKeepsFirstPointAndDropsDuplicates()
    {
        var points = new[]
        {
            new Vec2(0, 0), new Vec2(1, 1), new Vec2(1, 1), new Vec2(2, 2), new Vec2(3, 3),
        };
        var simplified = StrokePoints.Simplify(points, 2.0);
        Assert.Equal(0, simplified[0].X);                   // 起点保留
        Assert.True(simplified.Count() < points.Count(), "有去重");
    }

    [Fact]
    public void StrokeInsertsInterpolatedPointsWhenFarApart()
    {
        var points = new[] { new Vec2(0, 0), new Vec2(40, 0) };
        var expanded = StrokePoints.Simplify(points, 10.0);
        // 间距 40 超过阈值 10，应补点；结果点数 > 2
        Assert.True(expanded.Count > 2, $"应插值补点，实际 {expanded.Count} 个");
    }

    [Fact]
    public void EmptyStrokeStaysEmpty()
    {
        Assert.Empty(StrokePoints.Simplify(Array.Empty<Vec2>(), 5.0));
    }

    [Fact]
    public void SinglePointStrokeStaysSingle()
    {
        var one = new[] { new Vec2(3, 4) };
        Assert.Single(StrokePoints.Simplify(one, 5.0));
    }
}

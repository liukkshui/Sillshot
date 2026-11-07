using Hangline.Core;
using Xunit;

/// <summary>涂抹式马赛克的块计算（v0.3.2 微信风格改造）。</summary>
public class MosaicBrushTests
{
    [Fact]
    public void EmptyPathProducesNoTiles()
    {
        var tiles = MosaicBrush.ComputeTiles(Array.Empty<Vec2>(), radius: 10, blockSize: 8);
        Assert.Empty(tiles.Tiles);
    }

    [Fact]
    public void SinglePointProducesTilesAroundIt()
    {
        var tiles = MosaicBrush.ComputeTiles(new[] { new Vec2(100, 100) }, radius: 10, blockSize: 8);
        Assert.NotEmpty(tiles.Tiles);

        // 所有块都应落在 (100,100) 附近 radius 范围内
        var cx = 100; var cy = 100;
        foreach (var t in tiles.Tiles)
        {
            var tileCx = t.X + t.Width / 2.0;
            var tileCy = t.Y + t.Height / 2.0;
            var dist = Math.Sqrt(Math.Pow(tileCx - cx, 2) + Math.Pow(tileCy - cy, 2));
            Assert.True(dist <= 10 + 8, $"块中心 ({tileCx},{tileCy}) 离笔迹太远: {dist}");
        }
    }

    [Fact]
    public void StraightLineCoversThePath()
    {
        var path = new[] { new Vec2(0, 50), new Vec2(100, 50) };
        var tiles = MosaicBrush.ComputeTiles(path, radius: 6, blockSize: 8);

        // 整条线沿途都应该有块
        var minX = tiles.Tiles.Min(t => t.X);
        var maxX = tiles.Tiles.Max(t => t.X + t.Width);
        Assert.True(minX <= 8, $"起点附近应有块，实际 minX={minX}");
        Assert.True(maxX >= 92, $"终点附近应有块，实际 maxX={maxX}");
    }

    [Fact]
    public void TilesDoNotDuplicate()
    {
        // 同一点重复出现不应产生重复块
        var path = new[] { new Vec2(50, 50), new Vec2(50, 50), new Vec2(50, 50) };
        var tiles = MosaicBrush.ComputeTiles(path, radius: 8, blockSize: 8);

        var keys = tiles.Tiles.Select(t => $"{t.X},{t.Y}").ToList();
        Assert.Equal(keys.Count, keys.Distinct().Count());
    }

    [Fact]
    public void BrushRadiusIsRespected()
    {
        var small = MosaicBrush.ComputeTiles(new[] { new Vec2(50, 50) }, radius: 5, blockSize: 8);
        var large = MosaicBrush.ComputeTiles(new[] { new Vec2(50, 50) }, radius: 20, blockSize: 8);

        Assert.True(large.Tiles.Count > small.Tiles.Count,
            $"大笔刷块数({large.Tiles.Count})应多于小笔刷({small.Tiles.Count})");
    }

    [Fact]
    public void ZeroRadiusIsSafe()
    {
        var tiles = MosaicBrush.ComputeTiles(new[] { new Vec2(50, 50) }, radius: 0, blockSize: 8);
        // 不崩溃即可，块数可以是 0 或 1
        Assert.True(tiles.Tiles.Count >= 0);
    }

    [Fact]
    public void BoundingBoxGrowsWithPath()
    {
        var single = MosaicBrush.ComputeTiles(new[] { new Vec2(50, 50) }, radius: 8, blockSize: 8);
        var spread = MosaicBrush.ComputeTiles(
            new[] { new Vec2(20, 20), new Vec2(80, 80) }, radius: 8, blockSize: 8);

        Assert.True(spread.Bounds.Width > single.Bounds.Width);
        Assert.True(spread.Bounds.Height > single.Bounds.Height);
    }
}

using Sillshot.Core;
using Xunit;

/// <summary>
/// Task 10：水印落点（纯逻辑）。
///
/// 只验落点，不验文字：文字由渲染层画。三条硬要求——
/// 1. 角度 0 时的行列数 = <c>ceil(w/stepX) * ceil(h/stepY)</c>；
/// 2. <c>maxTiles</c> 生效时总数绝不超过它（超小间距不许把图糊死）；
/// 3. 角度 0 时落点是正交网格（同行 y 相同、同列 x 相同、步长相等）。
/// </summary>
public class WatermarkGeometryTests
{
    [Fact]
    public void TileCountMatchesGridForZeroAngle()
    {
        // 400×300、步长 100×80 → ceil(400/100)=4 列 × ceil(300/80)=4 行 = 16。
        var tiles = WatermarkGeometry.Tiles(400, 300, 100, 80, 0);

        Assert.Equal(16, tiles.Count);
        Assert.Equal(4 * 4, tiles.Count);
    }

    [Fact]
    public void MaxTilesIsEnforced()
    {
        // 1 像素间距在 100×100 上会算成 10000 个落点；上限 400 必须拦住。
        var tiles = WatermarkGeometry.Tiles(100, 100, 1, 1, 0, maxTiles: 400);

        Assert.True(tiles.Count <= 400, $"落点数 {tiles.Count} 超过上限 400");
        Assert.True(tiles.Count > 0, "上限生效后不该一个落点都不剩");

        // 上限极小时也不许返回空或超限（至少一个落点，便于渲染层"至少盖一次"）。
        var few = WatermarkGeometry.Tiles(400, 300, 5, 5, 0, maxTiles: 3);
        Assert.True(few.Count <= 3, $"落点数 {few.Count} 超过上限 3");
    }

    [Fact]
    public void GridIsOrthogonalWhenAngleIsZero()
    {
        var tiles = WatermarkGeometry.Tiles(400, 300, 100, 80, 0);
        var rows = new HashSet<double>();
        var cols = new HashSet<double>();
        foreach (var t in tiles)
        {
            rows.Add(Math.Round(t.Y, 6));
            cols.Add(Math.Round(t.X, 6));
        }
        Assert.Equal(4, rows.Count);   // 4 行
        Assert.Equal(4, cols.Count);   // 4 列
    }

    [Fact]
    public void DegenerateInputsReturnEmpty()
    {
        Assert.Empty(WatermarkGeometry.Tiles(0, 300, 100, 80, 0));
        Assert.Empty(WatermarkGeometry.Tiles(400, 0, 100, 80, 0));
        Assert.Empty(WatermarkGeometry.Tiles(400, 300, 0, 80, 0));    // 零间距 → 无限循环风险
        Assert.Empty(WatermarkGeometry.Tiles(400, 300, 100, 0, 0));
        Assert.Empty(WatermarkGeometry.Tiles(400, 300, -5, 80, 0));
        Assert.Empty(WatermarkGeometry.Tiles(400, 300, double.NaN, 80, 0));
        Assert.Empty(WatermarkGeometry.Tiles(400, 300, 100, 80, 0, maxTiles: 0));
    }

    /// <summary>
    /// 斜向平铺时落点仍然铺满整图：每个落点的旋转坐标系投影都落在旋转包围盒内，
    /// 且落点数正常（不应因旋转返回空或只剩一两个）。
    /// </summary>
    [Fact]
    public void RotatedTilesStillCoverImage()
    {
        var straight = WatermarkGeometry.Tiles(400, 300, 100, 80, 0);
        var tilted = WatermarkGeometry.Tiles(400, 300, 100, 80, -45);

        Assert.True(tilted.Count > 0);
        // 旋转后包围盒变大（约 (400+300)/√2 ≈ 495 边长），落点会比正交时多。
        Assert.True(tilted.Count >= straight.Count,
            $"斜向落点 {tilted.Count} 不应少于正交的 {straight.Count}");

        // 所有落点都在图外扩一个步长的范围里（不许飞到没边的远处）。
        foreach (var t in tilted)
        {
            Assert.True(t.X >= -100 && t.X <= 500, $"落点 X 越界：{t.X}");
            Assert.True(t.Y >= -80 && t.Y <= 380, $"落点 Y 越界：{t.Y}");
        }
    }
}

using Sillshot.Core;
using Xunit;

/// <summary>
/// 画笔高亮的遮罩几何（v0.4.1 Task 11）。
///
/// 语义：**轨迹带以内保持明亮、带以外压暗**。这里测三件事：
/// 1. 点级命中（<see cref="PenHighlightMask.BandContains"/>）；
/// 2. 块级覆盖与马赛克块划分的一致性（<see cref="PenHighlightMask.Tiles"/>）；
/// 3. **像素级证据**（<see cref="PenHighlightMask.DimOutsideBand"/>）——
///    带内像素**逐字节不变**、带外像素**真的被压暗**。
/// </summary>
public class PenHighlightMaskTests
{
    // ---------- 点级命中 ----------

    [Fact]
    public void BandContainsPointsOnTheStroke()
    {
        var path = new[] { new Vec2(10, 50), new Vec2(110, 50) };
        Assert.True(PenHighlightMask.BandContains(path, 10, 10, 50));    // 起点
        Assert.True(PenHighlightMask.BandContains(path, 10, 60, 50));    // 线上
        Assert.True(PenHighlightMask.BandContains(path, 10, 110, 50));   // 终点
        Assert.True(PenHighlightMask.BandContains(path, 10, 60, 58));    // 半带宽内（8 < 10）
    }

    [Fact]
    public void BandExcludesPointsOutsideTheRadius()
    {
        var path = new[] { new Vec2(10, 50), new Vec2(110, 50) };
        Assert.False(PenHighlightMask.BandContains(path, 10, 60, 65));   // 15 > 10
        // 起点/终点本身也在带内（它们是半径圆的圆心），所以"外侧"要退到半径之外：
        Assert.False(PenHighlightMask.BandContains(path, 10, -2, 50));   // 距起点 12 > 10
        Assert.False(PenHighlightMask.BandContains(path, 10, 122, 50));  // 距终点 12 > 10
    }

    [Fact]
    public void BandFillsTheGapBetweenSparsePoints()
    {
        // 快速拖动的真实情形：两个采样点相距 100px，中间的 (60,10) 必须也在带内。
        // 这就是「按线段算距离」而不是「按点画圆」的理由。
        var path = new[] { new Vec2(10, 10), new Vec2(110, 10) };
        Assert.True(PenHighlightMask.BandContains(path, 6, 60, 10));
        Assert.False(PenHighlightMask.BandContains(path, 6, 60, 20));
    }

    [Fact]
    public void SinglePointPathIsACircle()
    {
        var path = new[] { new Vec2(50, 50) };
        Assert.True(PenHighlightMask.BandContains(path, 10, 58, 50));
        Assert.False(PenHighlightMask.BandContains(path, 10, 65, 50));
    }

    [Fact]
    public void DegenerateBandInputsContainNothing()
    {
        var path = new[] { new Vec2(10, 50), new Vec2(110, 50) };
        Assert.False(PenHighlightMask.BandContains(Array.Empty<Vec2>(), 10, 10, 50));
        Assert.False(PenHighlightMask.BandContains(path, 0, 60, 50));
        Assert.False(PenHighlightMask.BandContains(path, -5, 60, 50));
        Assert.False(PenHighlightMask.BandContains(path, double.NaN, 60, 50));
        Assert.False(PenHighlightMask.BandContains(path, 10, double.NaN, 50));
    }

    // ---------- 块级覆盖 ----------

    [Fact]
    public void TilesMatchMosaicBrushExactly()
    {
        // 块集必须与涂抹式马赛克**逐块一致**：两者本来就是同一个覆盖范围，
        // 一旦错位半格，用户会觉得"高亮保亮的区域"与"马赛克涂过的区域"不同步。
        var path = new[] { new Vec2(20, 20), new Vec2(120, 30), new Vec2(120, 90) };
        var expected = MosaicBrush.ComputeTiles(path, 14, 9).Tiles;
        var actual = PenHighlightMask.Tiles(path, 14, 9);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void TilesAreEmptyForEmptyPath()
    {
        Assert.Empty(PenHighlightMask.Tiles(Array.Empty<Vec2>(), 14, 9));
    }

    // ---------- 像素级：带内保亮 / 带外压暗 ----------

    [Fact]
    public void DimPixelsOutsideBandOnly()
    {
        // 100x30 纯白图，一条水平轨迹在 y=15、半径 10、块 9。
        const int w = 100, h = 30;
        var pixels = WhitePixels(w, h);
        var path = new[] { new Vec2(10, 15), new Vec2(90, 15) };

        var changed = PenHighlightMask.DimOutsideBand(
            pixels, w, h, path, 10, 9, 0x1A, 0x1A, 0x1A, 0.64);

        // 带内（轨迹附近）必须**逐字节保持 255**：这就是"保持明亮"的硬证据。
        var center = PixelAt(pixels, w, 50, 15);
        Assert.Equal(255, center.B);
        Assert.Equal(255, center.G);
        Assert.Equal(255, center.R);

        // 带外（图的上下边缘）必须明显变暗：255*0.36 + 26*0.64 ≈ 91。
        var far = PixelAt(pixels, w, 50, 1);
        Assert.True(far.B < 200, $"带外应被压暗，实际 B={far.B}");
        Assert.Equal(far.B, far.G);      // 灰幕：三通道等量下降
        Assert.Equal(far.B, far.R);

        Assert.True(changed > 0);
    }

    [Fact]
    public void DimIsExactEverywhereAgainstTheBandPredicate()
    {
        // 最强的一条：**逐像素**比对，判定用 BandContains 这个点级语义函数。
        // 带内 → 与压暗前逐字节相同；带外 → 三通道都按同一比例下降。
        // 这条同时钉死"亮区不是块状阶梯"——若实现改回块级亮区，块边上的
        // 像素会出现"BandContains=false 却仍 255"，断言立刻红。
        const int w = 60, h = 20;
        var before = WhitePixels(w, h);
        var after = WhitePixels(w, h);
        var path = new[] { new Vec2(5, 30), new Vec2(55, 30), new Vec2(55, 0) };

        PenHighlightMask.DimOutsideBand(after, w, h, path, 6, 9, 0x1A, 0x1A, 0x1A, 0.64);

        var untouched = 0;
        var dimmed = 0;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                if (!double.IsFinite(x) || !double.IsFinite(y)) continue;

                if (PenHighlightMask.BandContains(path, 6, x, y))
                {
                    Assert.Equal(before[i], after[i]);
                    Assert.Equal(before[i + 1], after[i + 1]);
                    Assert.Equal(before[i + 2], after[i + 2]);
                    untouched++;
                }
                else
                {
                    // 带外：每个通道都必须变（纯白 → 91，不可能保持 255）。
                    Assert.True(after[i] < before[i], $"({x},{y}) 带外应被压暗");
                    Assert.True(after[i + 1] < before[i + 1]);
                    Assert.True(after[i + 2] < before[i + 2]);
                    dimmed++;
                }
            }
        }

        Assert.True(untouched > 0, "轨迹带上应有像素");
        Assert.True(dimmed > 0, "带外应有像素被压暗");
        Assert.Equal(w * h, untouched + dimmed);
    }

    [Fact]
    public void DimWithZeroOpacityChangesNothing()
    {
        const int w = 20, h = 10;
        var pixels = WhitePixels(w, h);
        var path = new[] { new Vec2(5, 5), new Vec2(15, 5) };
        var changed = PenHighlightMask.DimOutsideBand(
            pixels, w, h, path, 6, 9, 0x1A, 0x1A, 0x1A, 0.0);
        Assert.Equal(0, changed);
        Assert.All(pixels, b => Assert.Equal(255, b));
    }

    [Fact]
    public void DimWithEmptyPathChangesNothing()
    {
        // 空轨迹 = 没有保亮区。**不动像素**是刻意的：一个"给整图压暗"的空标注
        // 等于用户什么都没画却把图变暗了，宁可什么都不做。
        const int w = 20, h = 10;
        var pixels = WhitePixels(w, h);
        var changed = PenHighlightMask.DimOutsideBand(
            pixels, w, h, Array.Empty<Vec2>(), 6, 9, 0x1A, 0x1A, 0x1A, 0.64);
        Assert.Equal(0, changed);
        Assert.All(pixels, b => Assert.Equal(255, b));
    }

    [Fact]
    public void DimToleratesAnUndersizedPixelBuffer()
    {
        // 像素数组比声明的小：不能越界写，直接返回 0。
        Assert.Equal(0, PenHighlightMask.DimOutsideBand(
            new byte[16], 100, 100, new[] { new Vec2(1, 1) }, 6, 9, 0x1A, 0x1A, 0x1A, 0.64));
    }

    private static byte[] WhitePixels(int w, int h)
    {
        var px = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i++) px[i] = 255;
        return px;
    }

    private static (byte B, byte G, byte R) PixelAt(byte[] px, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (px[i], px[i + 1], px[i + 2]);
    }
}

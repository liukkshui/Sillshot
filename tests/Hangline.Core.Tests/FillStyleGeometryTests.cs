using Hangline.Core;
using Xunit;

/// <summary>
/// 填充样式（v0.5.0 阶段一，对齐 Snow Shot 的 SnowCanvasFillStyle）。
///
/// 四种样式：Solid / Border / Line / CrossLine。
/// 保护重点：线偏移不重复画边界、gap 非法时有兜底、方向语义不接反。
/// </summary>
public class FillStyleGeometryTests
{
    [Fact]
    public void Solid是实心且不需要画线()
    {
        Assert.True(FillStyleGeometry.IsSolid(FillStyleKind.Solid));
        Assert.False(FillStyleGeometry.IsStrokeOnly(FillStyleKind.Solid));
        Assert.False(FillStyleGeometry.NeedsLines(FillStyleKind.Solid));
    }

    [Fact]
    public void Border是只描边且不需要画线()
    {
        Assert.False(FillStyleGeometry.IsSolid(FillStyleKind.Border));
        Assert.True(FillStyleGeometry.IsStrokeOnly(FillStyleKind.Border));
        Assert.False(FillStyleGeometry.NeedsLines(FillStyleKind.Border));
    }

    [Fact]
    public void Line需要画线但不是交叉()
    {
        Assert.True(FillStyleGeometry.NeedsLines(FillStyleKind.Line));
        Assert.False(FillStyleGeometry.IsCrossed(FillStyleKind.Line));
        Assert.False(FillStyleGeometry.IsSolid(FillStyleKind.Line));
    }

    [Fact]
    public void CrossLine需要画线且是交叉()
    {
        Assert.True(FillStyleGeometry.NeedsLines(FillStyleKind.CrossLine));
        Assert.True(FillStyleGeometry.IsCrossed(FillStyleKind.CrossLine));
    }

    [Fact]
    public void 水平线沿高度方向按gap铺开()
    {
        // 矩形 100x50，gap 8 → 沿高度 50 铺：8,16,24,32,40,48 共 6 条
        var offsets = FillStyleGeometry.LineOffsets(100, 50, horizontal: true, gap: 8);

        Assert.Equal(6, offsets.Count);
        for (var i = 0; i < offsets.Count; i++)
        {
            Assert.Equal(8 * (i + 1), offsets[i], 6);
        }
    }

    [Fact]
    public void 垂直线沿宽度方向按gap铺开()
    {
        // 矩形 100x50，gap 8 → 沿宽度 100 铺：8..96 共 12 条
        var offsets = FillStyleGeometry.LineOffsets(100, 50, horizontal: false, gap: 8);

        Assert.Equal(12, offsets.Count);
    }

    [Fact]
    public void 偏移不含0与末端边界()
    {
        // 0 落在边界上会与描边重合；末端越出矩形
        var offsets = FillStyleGeometry.LineOffsets(64, 64, horizontal: false, gap: 8);

        Assert.DoesNotContain(0.0, offsets);
        Assert.DoesNotContain(64.0, offsets);
        Assert.All(offsets, o => Assert.True(o > 0 && o < 64, $"偏移 {o} 越出开区间 (0,64)"));
    }

    [Fact]
    public void 最后一条不足gap时也保留()
    {
        // 50 除以 8 余 2：最后一条 48 距边界只差 2，仍要保留
        var offsets = FillStyleGeometry.LineOffsets(100, 50, horizontal: true, gap: 8);

        Assert.Equal(48, offsets[^1], 6);
        Assert.True(50 - offsets[^1] < 8);
    }

    [Fact]
    public void 尺寸非正时返回空()
    {
        Assert.Empty(FillStyleGeometry.LineOffsets(0, 0, horizontal: true, gap: 8));
        Assert.Empty(FillStyleGeometry.LineOffsets(-5, 100, horizontal: true, gap: 8));
        Assert.Empty(FillStyleGeometry.LineOffsets(100, -5, horizontal: true, gap: 8));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void gap非法时用默认值8(double gap)
    {
        // 高度 20，兜底 gap 8 → 8,16
        var offsets = FillStyleGeometry.LineOffsets(100, 20, horizontal: true, gap: gap);

        Assert.Equal(new[] { 8.0, 16.0 }, offsets);
    }

    [Fact]
    public void Lines对Solid和Border返回空()
    {
        Assert.Empty(FillStyleGeometry.Lines(FillStyleKind.Solid, 100, 100, 10));
        Assert.Empty(FillStyleGeometry.Lines(FillStyleKind.Border, 100, 100, 10));
    }

    [Fact]
    public void Lines对Line只返回水平线()
    {
        var lines = FillStyleGeometry.Lines(FillStyleKind.Line, 100, 40, 10);

        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.Equal(FillLineDirection.Horizontal, l.Direction));
        Assert.Equal(new[] { 10.0, 20.0, 30.0 }, lines.Select(l => l.Offset));
    }

    [Fact]
    public void Lines对CrossLine返回水平加垂直两组()
    {
        // 100x40，gap 10 → 水平 3 条（按高 40），垂直 9 条（按宽 100）
        var lines = FillStyleGeometry.Lines(FillStyleKind.CrossLine, 100, 40, 10);

        var horizontal = lines.Where(l => l.Direction == FillLineDirection.Horizontal).ToList();
        var vertical = lines.Where(l => l.Direction == FillLineDirection.Vertical).ToList();

        Assert.Equal(3, horizontal.Count);
        Assert.Equal(9, vertical.Count);
        Assert.Equal(12, lines.Count);
    }

    [Fact]
    public void CrossLine方向语义不接反()
    {
        // 反过来：宽 40 高 100
        var lines = FillStyleGeometry.Lines(FillStyleKind.CrossLine, 40, 100, 10);

        var horizontal = lines.Count(l => l.Direction == FillLineDirection.Horizontal);
        var vertical = lines.Count(l => l.Direction == FillLineDirection.Vertical);

        // 高度 100 → 水平 9 条；宽度 40 → 垂直 3 条
        Assert.Equal(9, horizontal);
        Assert.Equal(3, vertical);
    }

    // ---------- 补充边界用例 ----------

    [Fact]
    public void NaN线距同样回落默认值()
    {
        // NaN 参与比较恒为 false，兜底条件必须写成 !(gap > 0) 才拦得住。
        var withNaN = FillStyleGeometry.LineOffsets(100, 20, horizontal: true, gap: double.NaN);

        Assert.Equal(new[] { 8.0, 16.0 }, withNaN);
    }

    [Fact]
    public void 边长不足一个gap时不画线()
    {
        // 边长 < 一个 gap 时装不下一整条线，必须返回空，否则线会紧贴边界糊成一团。
        Assert.Empty(FillStyleGeometry.LineOffsets(4, 100, horizontal: false, gap: 8));
        Assert.Empty(FillStyleGeometry.LineOffsets(9, 9, horizontal: false, gap: 10));
        // 边长恰好等于一个 gap：那一条正好落在边界上，同样剔除。
        Assert.Empty(FillStyleGeometry.LineOffsets(8, 100, horizontal: false, gap: 8));
    }

    [Fact]
    public void 恰好落在边界上的那一条被剔除()
    {
        // 64 = 8 * 8：第 8 条偏移正好是 64（= 边界），落在描边上，剔除后只剩 7 条。
        var offsets = FillStyleGeometry.LineOffsets(64, 64, horizontal: false, gap: 8);

        Assert.Equal(7, offsets.Count);
        Assert.Equal(56, offsets[^1], 6);
    }

    [Fact]
    public void 小数gap下间距均匀不漂移()
    {
        // 小数 gap（按 DPI 缩放后的 2.5px）不能因浮点累加产生疏密不均。
        var offsets = FillStyleGeometry.LineOffsets(10, 10, horizontal: false, gap: 2.5);

        Assert.Equal(new[] { 2.5, 5.0, 7.5 }, offsets);
    }

    [Fact]
    public void 偏移量严格递增()
    {
        var offsets = FillStyleGeometry.LineOffsets(200, 120, horizontal: true, gap: 10);

        for (var i = 1; i < offsets.Count; i++)
        {
            Assert.True(offsets[i] > offsets[i - 1],
                $"第 {i} 条偏移 {offsets[i]} 未大于前一条 {offsets[i - 1]}");
        }
    }

    [Fact]
    public void NaN尺寸不画线()
    {
        Assert.Empty(FillStyleGeometry.LineOffsets(double.NaN, 100, horizontal: false, gap: 8));
        Assert.Empty(FillStyleGeometry.LineOffsets(100, double.NaN, horizontal: true, gap: 8));
    }

    [Fact]
    public void 四种样式在实心与描边上互斥()
    {
        // 实心 / 仅描边是互斥属性：全枚举里各只有一个为真，否则渲染会同时填充又描边。
        var kinds = Enum.GetValues<FillStyleKind>();

        Assert.Equal(new[] { FillStyleKind.Solid }, kinds.Where(FillStyleGeometry.IsSolid).ToArray());
        Assert.Equal(new[] { FillStyleKind.Border }, kinds.Where(FillStyleGeometry.IsStrokeOnly).ToArray());
        Assert.Equal(
            new[] { FillStyleKind.Line, FillStyleKind.CrossLine },
            kinds.Where(FillStyleGeometry.NeedsLines).ToArray());
        Assert.Equal(new[] { FillStyleKind.CrossLine }, kinds.Where(FillStyleGeometry.IsCrossed).ToArray());
    }
}

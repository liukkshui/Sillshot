using Hangline.Core;
using Xunit;

/// <summary>
/// 吸附与网格（v0.5.0 阶段三，对齐 Snow Shot 的 SnapConfig / GridConfig）。
///
/// 重点保护：
/// 1. 默认**关闭**（照抄源码），不能悄悄影响既有拖动手感；
/// 2. 阈值 8px 之外不吸；
/// 3. X/Y 两轴独立求解，一个吸上不能连带另一个。
/// </summary>
public class SnappingTests
{
    private static SnapConfig On() => new() { Enabled = true };

    // ---------- 配置默认值 ----------

    [Fact]
    public void 默认关闭吸附()
    {
        var config = new SnapConfig();

        Assert.False(config.Enabled);
        Assert.True(config.EnablePointSnaps);
        Assert.True(config.EnableGapSnaps);
        Assert.True(config.ShowGuides);
        Assert.False(config.ShowGapSize);
    }

    [Fact]
    public void 默认参数与源码一致()
    {
        var config = new SnapConfig();

        Assert.Equal(8.0, config.Distance);
        Assert.Equal(1.0, config.LineWidth);
        Assert.Equal(8.0, config.MarkerSize);
        Assert.Equal(4.0, config.GapDashLength);
        Assert.Equal(4.0, config.GapDashGap);
        Assert.Equal(new SnapColor(0xFF, 0x6B, 0x6B, 0xFF), config.LineColor);
    }

    [Fact]
    public void 网格默认关闭且边长20()
    {
        var grid = new GridConfig();

        Assert.False(grid.Enabled);
        Assert.Equal(20.0, grid.Size);
    }

    // ---------- 关闭时不生效 ----------

    [Fact]
    public void 未启用时返回零位移()
    {
        var dragged = new Box(3, 3, 10, 10);
        var others = new[] { new Box(0, 0, 10, 10) };

        var result = Snapping.Compute(dragged, others, 100, 100, new SnapConfig());

        Assert.False(result.Snapped);
        Assert.Equal(0, result.Dx);
        Assert.Equal(0, result.Dy);
    }

    // ---------- 边缘吸附 ----------

    [Fact]
    public void 左边靠近目标左边时吸上()
    {
        // 拖动框左边在 3，目标左边在 0，距离 3 < 8
        var dragged = new Box(3, 50, 10, 10);
        var others = new[] { new Box(0, 0, 10, 10) };

        var result = Snapping.Compute(dragged, others, 500, 500, On());

        Assert.Equal(-3, result.Dx);
        Assert.True(result.Snapped);
    }

    [Fact]
    public void 距离超过阈值不吸()
    {
        // 左边在 20，目标左边 0，距离 20 > 8
        var dragged = new Box(20, 50, 10, 10);
        var others = new[] { new Box(0, 0, 10, 10) };

        var result = Snapping.Compute(dragged, others, 500, 500, On());

        Assert.Equal(0, result.Dx);
    }

    [Fact]
    public void 中线也能吸()
    {
        // 拖动框 5..15，中线 10；目标左边 8（距离 2）。
        // 但目标本身从 8 起宽 100，它的左边 8 距离拖动框「左边 5」只有 3，
        // 按「边缘优先于中线」的规则会吸边缘（-3）而不是中线（-2）。
        // 想单独验证中线，就让目标只在中线附近产出候选。
        var dragged = new Box(5, 50, 10, 10);
        var others = new[] { new Box(10, 0, 100, 10) };

        var result = Snapping.Compute(dragged, others, 500, 500, On());

        // 目标左边 10 与拖动框左边 5 距离 5；与中线 10 距离 0 → 中线更近，吸中线
        Assert.Equal(5, result.Dx);
    }

    [Fact]
    public void 画布边界可吸()
    {
        // 拖动框左边 3，画布左边 0
        var dragged = new Box(3, 50, 10, 10);

        var result = Snapping.Compute(dragged, Array.Empty<Box>(), 500, 500, On());

        Assert.Equal(-3, result.Dx);
    }

    [Fact]
    public void XY两轴独立求解()
    {
        // X 需要吸（3→0），Y 不需要吸（100 距任何目标都远）
        var dragged = new Box(3, 100, 10, 10);
        var others = new[] { new Box(0, 0, 10, 10) };

        var result = Snapping.Compute(dragged, others, 500, 500, On());

        Assert.Equal(-3, result.Dx);
        Assert.Equal(0, result.Dy);
    }

    [Fact]
    public void 取最近的吸附目标()
    {
        // 拖动框左边 7；目标左边 0（距离 7）、目标左边 6（距离 1）→ 吸 6
        var dragged = new Box(7, 300, 10, 10);
        var others = new[]
        {
            new Box(0, 0, 10, 10),
            new Box(6, 200, 10, 10),
        };

        var result = Snapping.Compute(dragged, others, 500, 500, On());

        Assert.Equal(-1, result.Dx);
    }

    // ---------- 参考线 ----------

    [Fact]
    public void 吸上时产生参考线()
    {
        var dragged = new Box(3, 50, 10, 10);
        var others = new[] { new Box(0, 0, 10, 10) };

        var result = Snapping.Compute(dragged, others, 500, 500, On());

        Assert.NotEmpty(result.Guides);
        Assert.Contains(result.Guides, g => g.Axis == SnapAxis.Vertical && g.Position == 0);
    }

    [Fact]
    public void 关闭参考线时仍吸附但不给线()
    {
        var config = On();
        config.ShowGuides = false;

        var dragged = new Box(3, 50, 10, 10);
        var others = new[] { new Box(0, 0, 10, 10) };

        var result = Snapping.Compute(dragged, others, 500, 500, config);

        Assert.Equal(-3, result.Dx);
        Assert.Empty(result.Guides);
    }

    // ---------- 网格 ----------

    [Fact]
    public void 网格启用时吸到网格线()
    {
        var config = On();
        config.EnablePointSnaps = false;      // 只测网格
        var grid = new GridConfig { Enabled = true, Size = 20 };

        // 左边 23 → 最近网格线 20，距离 3 < 8
        var dragged = new Box(23, 300, 10, 10);

        var result = Snapping.Compute(dragged, Array.Empty<Box>(), 500, 500, config, grid);

        Assert.Equal(-3, result.Dx);
    }

    [Fact]
    public void SnapToGrid按四舍五入对齐()
    {
        Assert.Equal(20, Snapping.SnapToGrid(23, 20));
        Assert.Equal(20, Snapping.SnapToGrid(18, 20));
        Assert.Equal(40, Snapping.SnapToGrid(31, 20));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void SnapToGrid网格非法时原样返回(double size)
    {
        Assert.Equal(37, Snapping.SnapToGrid(37, size));
    }

    // ---------- 边界情况 ----------

    [Fact]
    public void 空目标集仍能吸画布边界()
    {
        var dragged = new Box(2, 2, 10, 10);

        var result = Snapping.Compute(dragged, Array.Empty<Box>(), 500, 500, On());

        Assert.Equal(-2, result.Dx);
        Assert.Equal(-2, result.Dy);
    }

    [Fact]
    public void 配置为null时安全返回零位移()
    {
        var result = Snapping.Compute(
            new Box(3, 3, 10, 10), Array.Empty<Box>(), 100, 100, null!);

        Assert.Equal(0, result.Dx);
        Assert.Equal(0, result.Dy);
    }

    [Fact]
    public void 关闭点吸附后不再吸其它标注()
    {
        var config = On();
        config.EnablePointSnaps = false;

        var dragged = new Box(3, 50, 10, 10);
        var others = new[] { new Box(0, 0, 10, 10) };

        var result = Snapping.Compute(dragged, others, 500, 500, config);

        Assert.Equal(0, result.Dx);
    }
}

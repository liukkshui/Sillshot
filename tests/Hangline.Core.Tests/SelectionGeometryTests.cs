using Hangline.Core;
using Xunit;

/// <summary>
/// 选中系统的纯逻辑（v0.5.0 阶段二，对齐 Snow Shot 的 Select 工具）。
///
/// 覆盖：命中测试、包围盒合并、6 种对齐、2 种分布。
/// 这些都能脱离 UI 单测，是选中功能正确性的基础。
/// </summary>
public class SelectionGeometryTests
{
    // ---------- 命中测试 ----------

    [Fact]
    public void 点在矩形内为真_含边界()
    {
        var box = new Box(10, 20, 100, 50);

        Assert.True(SelectionGeometry.Contains(box, new Vec2(10, 20)));      // 左上角
        Assert.True(SelectionGeometry.Contains(box, new Vec2(110, 70)));     // 右下角
        Assert.True(SelectionGeometry.Contains(box, new Vec2(60, 45)));      // 中心
    }

    [Fact]
    public void 点在矩形外为假()
    {
        var box = new Box(10, 20, 100, 50);

        Assert.False(SelectionGeometry.Contains(box, new Vec2(9.9, 45)));
        Assert.False(SelectionGeometry.Contains(box, new Vec2(110.1, 45)));
        Assert.False(SelectionGeometry.Contains(box, new Vec2(60, 19.9)));
        Assert.False(SelectionGeometry.Contains(box, new Vec2(60, 70.1)));
    }

    [Fact]
    public void 八个手柄的中心点位置正确()
    {
        var box = new Box(0, 0, 100, 50);

        Assert.Equal(new Vec2(0, 0), SelectionGeometry.HandleCentre(box, SelectionHandle.TopLeft));
        Assert.Equal(new Vec2(50, 0), SelectionGeometry.HandleCentre(box, SelectionHandle.Top));
        Assert.Equal(new Vec2(100, 0), SelectionGeometry.HandleCentre(box, SelectionHandle.TopRight));
        Assert.Equal(new Vec2(100, 25), SelectionGeometry.HandleCentre(box, SelectionHandle.Right));
        Assert.Equal(new Vec2(100, 50), SelectionGeometry.HandleCentre(box, SelectionHandle.BottomRight));
        Assert.Equal(new Vec2(50, 50), SelectionGeometry.HandleCentre(box, SelectionHandle.Bottom));
        Assert.Equal(new Vec2(0, 50), SelectionGeometry.HandleCentre(box, SelectionHandle.BottomLeft));
        Assert.Equal(new Vec2(0, 25), SelectionGeometry.HandleCentre(box, SelectionHandle.Left));
    }

    [Fact]
    public void 手柄命中判定有半径容差()
    {
        var box = new Box(0, 0, 100, 50);

        // 正中命中
        Assert.True(SelectionGeometry.HitHandle(box, new Vec2(0, 0), SelectionHandle.TopLeft));

        // 落在容差半径内仍命中
        var near = SelectionGeometry.HandleHitRadius * 0.9;
        Assert.True(SelectionGeometry.HitHandle(box, new Vec2(near, near), SelectionHandle.TopLeft));

        // 超出容差不算
        var far = SelectionGeometry.HandleHitRadius * 2;
        Assert.False(SelectionGeometry.HitHandle(box, new Vec2(far, far), SelectionHandle.TopLeft));
    }

    [Fact]
    public void 命中某个手柄不会误判其它手柄()
    {
        var box = new Box(0, 0, 200, 200);

        Assert.False(SelectionGeometry.HitHandle(box, new Vec2(0, 0), SelectionHandle.BottomRight));
        Assert.False(SelectionGeometry.HitHandle(box, new Vec2(200, 200), SelectionHandle.TopLeft));
    }

    // ---------- 包围盒合并 ----------

    [Fact]
    public void 合并多个矩形得到外接包围盒()
    {
        var boxes = new[]
        {
            new Box(10, 10, 20, 20),   // 10..30
            new Box(50, 5, 10, 40),    // 50..60, 5..45
            new Box(0, 60, 100, 10),   // 0..100, 60..70
        };

        var union = SelectionGeometry.Union(boxes);

        Assert.NotNull(union);
        Assert.Equal(0, union!.Value.X);
        Assert.Equal(5, union.Value.Y);
        Assert.Equal(100, union.Value.Width);   // 0..100
        Assert.Equal(65, union.Value.Height);   // 5..70
    }

    [Fact]
    public void 空集合返回null()
    {
        Assert.Null(SelectionGeometry.Union(Array.Empty<Box>()));
    }

    [Fact]
    public void 单个矩形合并后是自己()
    {
        var box = new Box(7, 9, 11, 13);

        var union = SelectionGeometry.Union(new[] { box });

        Assert.Equal(box, union!.Value);
    }

    // ---------- 对齐 ----------

    [Fact]
    public void 左对齐把各盒左边拉到同一条线()
    {
        var boxes = new[]
        {
            new Box(10, 0, 20, 20),
            new Box(50, 30, 30, 20),
        };

        var offsets = SelectionGeometry.AlignOffsets(boxes, SelectionAlignment.AlignLeft);

        // 包围盒左边是 10：第一个不动，第二个左移到 10
        Assert.Equal(new Vec2(0, 0), offsets[0]);
        Assert.Equal(new Vec2(-40, 0), offsets[1]);
    }

    [Fact]
    public void 右对齐把各盒右边拉到同一条线()
    {
        var boxes = new[]
        {
            new Box(10, 0, 20, 20),    // 右 30
            new Box(50, 30, 30, 20),   // 右 80
        };

        var offsets = SelectionGeometry.AlignOffsets(boxes, SelectionAlignment.AlignRight);

        // 包围盒右边是 80
        Assert.Equal(new Vec2(50, 0), offsets[0]);
        Assert.Equal(new Vec2(0, 0), offsets[1]);
    }

    [Fact]
    public void 水平居中对齐按中心线对齐()
    {
        var boxes = new[]
        {
            new Box(0, 0, 20, 20),     // 中心 10
            new Box(100, 0, 40, 20),   // 中心 120，包围盒 0..140，中心 70
        };

        var offsets = SelectionGeometry.AlignOffsets(boxes, SelectionAlignment.AlignCenterHorizontally);

        Assert.Equal(new Vec2(60, 0), offsets[0]);   // 0→60，中心变 70
        Assert.Equal(new Vec2(-50, 0), offsets[1]);  // 100→50，中心变 70
    }

    [Fact]
    public void 上对齐与下对齐只改Y()
    {
        var boxes = new[]
        {
            new Box(0, 10, 20, 20),    // 10..30
            new Box(50, 100, 20, 40),  // 100..140
        };

        var top = SelectionGeometry.AlignOffsets(boxes, SelectionAlignment.AlignTop);
        Assert.Equal(new Vec2(0, 0), top[0]);
        Assert.Equal(new Vec2(0, -90), top[1]);

        var bottom = SelectionGeometry.AlignOffsets(boxes, SelectionAlignment.AlignBottom);
        Assert.Equal(new Vec2(0, 110), bottom[0]);
        Assert.Equal(new Vec2(0, 0), bottom[1]);
    }

    [Fact]
    public void 垂直居中对齐只改Y()
    {
        var boxes = new[]
        {
            new Box(0, 0, 20, 20),     // 中心 10
            new Box(0, 100, 20, 40),   // 中心 120，包围盒 0..140，中心 70
        };

        var offsets = SelectionGeometry.AlignOffsets(boxes, SelectionAlignment.AlignCenterVertically);

        Assert.Equal(new Vec2(0, 60), offsets[0]);
        Assert.Equal(new Vec2(0, -50), offsets[1]);
    }

    [Fact]
    public void 单个物体对齐偏移为零()
    {
        var boxes = new[] { new Box(10, 20, 30, 40) };

        foreach (var alignment in new[]
                 {
                     SelectionAlignment.AlignLeft, SelectionAlignment.AlignRight,
                     SelectionAlignment.AlignTop, SelectionAlignment.AlignBottom,
                     SelectionAlignment.AlignCenterHorizontally,
                     SelectionAlignment.AlignCenterVertically,
                 })
        {
            var offsets = SelectionGeometry.AlignOffsets(boxes, alignment);

            Assert.Equal(new Vec2(0, 0), offsets[0]);
        }
    }

    // ---------- 分布 ----------

    [Fact]
    public void 水平分布让中间项等间距_两端不动()
    {
        var boxes = new[]
        {
            new Box(0, 0, 10, 10),      // 0..10
            new Box(20, 0, 10, 10),     // 20..30
            new Box(100, 0, 10, 10),    // 100..110
        };

        var offsets = SelectionGeometry.DistributeOffsets(boxes, horizontal: true);

        // 总跨度 110，总宽 30，两个间隙 → gap = (110-30)/2 = 40
        // 中间那个应移到 10+40 = 50
        Assert.Equal(0, offsets[0].X);          // 第一个不动
        Assert.Equal(30, offsets[1].X);         // 20 → 50
        Assert.Equal(0, offsets[2].X);          // 最后一个不动
    }

    [Fact]
    public void 垂直分布两端不动()
    {
        var boxes = new[]
        {
            new Box(0, 0, 10, 10),
            new Box(0, 20, 10, 10),
            new Box(0, 100, 10, 10),
        };

        var offsets = SelectionGeometry.DistributeOffsets(boxes, horizontal: false);

        Assert.Equal(0, offsets[0].Y);
        Assert.Equal(30, offsets[1].Y);
        Assert.Equal(0, offsets[2].Y);
    }

    [Fact]
    public void 少于三项无法分布_返回全零()
    {
        var two = new[] { new Box(0, 0, 10, 10), new Box(100, 0, 10, 10) };

        var offsets = SelectionGeometry.DistributeOffsets(two, horizontal: true);

        Assert.Equal(2, offsets.Count);
        Assert.All(offsets, o => Assert.Equal(new Vec2(0, 0), o));
    }

    [Fact]
    public void 空集合分布返回空()
    {
        Assert.Empty(SelectionGeometry.DistributeOffsets(Array.Empty<Box>(), horizontal: true));
    }
}

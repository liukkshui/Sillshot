using System.Collections.Generic;
using Sillshot.Core;
using Xunit;

/// <summary>
/// 擦除剔除（v0.4.1 Task 6，纯逻辑）。
///
/// 语义要点：擦除**不是画白色**，而是让被它覆盖的其它标注从结果里消失。
/// 判定用标注 **Bounds 中心点**是否落在擦除区域内——不用整框求交。
/// </summary>
public class EraseMaskTests
{
    /// <summary>测试用最小「标注」：只有一个包围盒。</summary>
    private sealed record BoxItem(string Name, Rect2 Bounds);

    private static Rect2 BoundsOf(BoxItem b) => b.Bounds;

    [Fact]
    public void RectContainsInsideNotOutside()
    {
        var region = EraseRegion.ForRect(10, 20, 100, 50);

        // 内部与边界都算在区域内（与 SpotlightMask 的矩形洞判定一致）。
        Assert.True(EraseMask.Contains(region, 10, 20));
        Assert.True(EraseMask.Contains(region, 60, 45));
        Assert.True(EraseMask.Contains(region, 110, 70));

        // 四个方向各差一点，都必须在外面。
        Assert.False(EraseMask.Contains(region, 9, 45));
        Assert.False(EraseMask.Contains(region, 111, 45));
        Assert.False(EraseMask.Contains(region, 60, 19));
        Assert.False(EraseMask.Contains(region, 60, 71));
    }

    [Fact]
    public void PenCircleContainsWithinRadius()
    {
        var region = EraseRegion.ForPath(new[] { new Vec2(50, 50) }, radius: 10);

        Assert.True(EraseMask.Contains(region, 50, 50));       // 圆心
        Assert.True(EraseMask.Contains(region, 60, 50));       // 正好在半径上
        Assert.True(EraseMask.Contains(region, 45, 42));       // 圆内（距离 ≈ 9.43）

        Assert.False(EraseMask.Contains(region, 61, 50));      // 圆外 1px
        Assert.False(EraseMask.Contains(region, 50, 61));
    }

    [Fact]
    public void PenSegmentBetweenPointsIsCovered()
    {
        // 快速划动时鼠标采样点之间可能有几十像素空隙；线段中点也必须算被覆盖，
        // 否则「涂过去」的中间一段会漏擦。
        var region = EraseRegion.ForPath(new[] { new Vec2(0, 50), new Vec2(100, 50) }, radius: 5);

        Assert.True(EraseMask.Contains(region, 50, 50));       // 线段中点
        Assert.True(EraseMask.Contains(region, 50, 54));       // 中点 + 4（半径内）

        Assert.False(EraseMask.Contains(region, 50, 56));      // 中点 + 6（半径外）
    }

    [Fact]
    public void FilterRemovesAnnotationsWhoseCenterIsInside()
    {
        var a = new BoxItem("inside", new Rect2(20, 30, 10, 10));      // 中心 (25,35)
        var b = new BoxItem("outside", new Rect2(120, 130, 10, 10));   // 中心 (125,135)

        var region = EraseRegion.ForRect(0, 0, 50, 50);
        var kept = EraseMask.Filter(new[] { a, b }, new[] { region }, BoundsOf);

        Assert.Single(kept);
        Assert.Equal("outside", kept[0].Name);
    }

    [Fact]
    public void FilterKeepsAnnotationWhoseCenterIsOutsideEvenIfBoundsOverlap()
    {
        // 核心语义：一个大箭头只是**边角**被擦除框压到，中心点在外面，必须保留。
        // 若改用整框求交，这个大箭头会被误擦——用户会觉得「我明明只擦那一小块」。
        var bigArrow = new BoxItem("bigArrow", new Rect2(0, 0, 400, 40));   // 中心 (200,20)
        var region = EraseRegion.ForRect(380, 10, 40, 40);                   // 只压到右端

        Assert.True(region.Rect!.Value.Width > 0);
        var kept = EraseMask.Filter(new[] { bigArrow }, new[] { region }, BoundsOf);

        // 包围盒确实有交叠，但中心点在区域外，所以保留。
        Assert.Single(kept);
        Assert.Equal("bigArrow", kept[0].Name);
    }

    [Fact]
    public void FilterKeepsEverythingWhenNoErasers()
    {
        var items = new[]
        {
            new BoxItem("a", new Rect2(0, 0, 10, 10)),
            new BoxItem("b", new Rect2(100, 100, 10, 10)),
        };

        var kept = EraseMask.Filter(items, Array.Empty<EraseRegion>(), BoundsOf);

        Assert.Equal(2, kept.Count);
    }

    [Fact]
    public void FilterPreservesOrder()
    {
        var items = new[]
        {
            new BoxItem("first", new Rect2(0, 0, 10, 10)),
            new BoxItem("second", new Rect2(20, 0, 10, 10)),
            new BoxItem("third", new Rect2(40, 0, 10, 10)),
            new BoxItem("fourth", new Rect2(60, 0, 10, 10)),
        };

        // 擦掉中间两个，剩下的顺序必须还是 first → fourth。
        var region = EraseRegion.ForRect(15, -10, 45, 30);
        var kept = EraseMask.Filter(items, new[] { region }, BoundsOf);

        Assert.Equal(new[] { "first", "fourth" }, kept.Select(i => i.Name).ToArray());
    }

    [Fact]
    public void FilterDropsEraserItself()
    {
        // 擦除标注自己的中心点在自己的矩形区域内，所以会被自己剔掉——
        // 「擦除自身不画任何东西」不需要额外的特判。
        var region = EraseRegion.ForRect(10, 10, 100, 100);
        var eraserSelf = new BoxItem("eraser", new Rect2(10, 10, 100, 100));  // 中心 (60,60)
        var other = new BoxItem("other", new Rect2(200, 200, 10, 10));

        var kept = EraseMask.Filter(new[] { eraserSelf, other }, new[] { region }, BoundsOf);

        Assert.Single(kept);
        Assert.Equal("other", kept[0].Name);
    }

    [Fact]
    public void EmptyPathContainsNothing()
    {
        // 空画笔轨迹 = 不擦任何东西（用户只是点了一下就松手）。
        var region = EraseRegion.ForPath(Array.Empty<Vec2>(), radius: 20);

        Assert.False(EraseMask.Contains(region, 0, 0));
        Assert.False(EraseMask.Contains(region, 50, 50));

        var items = new[]
        {
            new BoxItem("a", new Rect2(40, 40, 20, 20)),
            new BoxItem("b", new Rect2(80, 80, 20, 20)),
        };
        var kept = EraseMask.Filter(items, new[] { region }, BoundsOf);

        Assert.Equal(2, kept.Count);
    }

    [Fact]
    public void DegenerateRectContainsNothing()
    {
        // 退化矩形（0 宽 / 负数 / NaN）不包含任何点：宁可擦不掉，也不要算出怪结果。
        Assert.False(EraseMask.Contains(EraseRegion.ForRect(10, 10, 0, 50), 10, 30));
        Assert.False(EraseMask.Contains(EraseRegion.ForRect(10, 10, 50, 0), 30, 10));
        Assert.False(EraseMask.Contains(EraseRegion.ForRect(10, 10, -5, 50), 10, 30));
        Assert.False(EraseMask.Contains(EraseRegion.ForRect(10, 10, double.NaN, 50), 10, 30));
    }

    [Fact]
    public void TwoErasersBothApply()
    {
        // 两个擦除区域各自剔掉自己的目标；一条被任一个覆盖就出局。
        var a = new BoxItem("a", new Rect2(0, 0, 10, 10));      // 中心 (5,5)
        var b = new BoxItem("b", new Rect2(100, 0, 10, 10));    // 中心 (105,5)
        var c = new BoxItem("c", new Rect2(0, 100, 10, 10));    // 中心 (5,105)

        var r1 = EraseRegion.ForRect(0, 0, 20, 20);             // 盖 a
        var r2 = EraseRegion.ForPath(new[] { new Vec2(105, 5) }, radius: 5);  // 盖 b

        var kept = EraseMask.Filter(new[] { a, b, c }, new[] { r1, r2 }, BoundsOf);

        Assert.Single(kept);
        Assert.Equal("c", kept[0].Name);
    }

    // ── v0.4.1 最终审阅 I-3：显式「不可擦除」谓词 ──

    /// <summary>
    /// 带 isUnremovable 谓词时，被标记的对象即使中心点落在擦除区域内也保留。
    /// 这钉住「水印不被擦除」是代码保证，不是 Bounds 极大的几何巧合。
    /// </summary>
    [Fact]
    public void UnremovableSurvivesEvenWhenCovered()
    {
        var region = EraseRegion.ForRect(0, 0, 200, 200);
        var covered = new object();
        var unremovable = new object();

        var kept = EraseMask.Filter(
            new[] { covered, unremovable },
            new[] { region },
            _ => new Rect2(100, 100, 1, 1),      // 两者中心都在区域内
            a => a == unremovable);              // 只有后者不可擦除

        Assert.Single(kept);
        Assert.Same(unremovable, kept[0]);
    }

    /// <summary>不传谓词时行为完全不变（维持既有的「全被擦掉」语义）。</summary>
    [Fact]
    public void NoPredicateKeepsExistingBehaviour()
    {
        var region = EraseRegion.ForRect(0, 0, 200, 200);
        var a1 = new object();

        var kept = EraseMask.Filter(
            new[] { a1 },
            new[] { region },
            _ => new Rect2(100, 100, 1, 1));

        Assert.Empty(kept);
    }
}
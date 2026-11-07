using Hangline.Core;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// Task 6 探针（不是产品测试，是给报告的"真实输出"证据）。
///
/// 覆盖两件事：
/// 1. 3 个标注 + 1 个擦除框 → Filter 返回 2 个，且被剔的正是被盖住的那个；
/// 2. **撤销擦除后标注恢复**——UndoStack 完全不动，撤销只弹栈顶，
///    擦除从列表里消失后被擦掉的标注自动重新出现。
/// </summary>
public class EraseMaskProbeTests
{
    private readonly ITestOutputHelper _out;

    public EraseMaskProbeTests(ITestOutputHelper output) => _out = output;

    private sealed record Item(string Kind, Rect2 Bounds)
    {
        public override string ToString() => $"{Kind}@({Bounds.X},{Bounds.Y},{Bounds.Width},{Bounds.Height})";
    }

    private static Rect2 B(Item i) => i.Bounds;

    [Fact]
    public void ProbeThreeAnnotationsPlusOneEraser()
    {
        // 三个标注：矩形 / 箭头 / 文字，各在一个明显不同的位置。
        var rectAnn = new Item("矩形", new Rect2(10, 10, 60, 40));        // 中心 (40, 30)
        var arrowAnn = new Item("箭头", new Rect2(200, 100, 120, 30));    // 中心 (260, 115)
        var textAnn = new Item("文字", new Rect2(400, 300, 80, 28));      // 中心 (440, 314)

        // 一个擦除框，只盖住"箭头"的中心。
        var eraser = EraseRegion.ForRect(230, 95, 60, 40);   // x∈[230,290], y∈[95,135]

        var all = new[] { rectAnn, arrowAnn, textAnn };
        var kept = EraseMask.Filter(all, new[] { eraser }, B);

        _out.WriteLine("输入标注: " + string.Join(" | ", all.Select(a => a.ToString())));
        _out.WriteLine("擦除区域: Rect(" + eraser.Rect!.Value.X + "," + eraser.Rect!.Value.Y
            + "," + eraser.Rect!.Value.Width + "," + eraser.Rect!.Value.Height + ")");
        _out.WriteLine("保留条数: " + kept.Count);
        _out.WriteLine("保留标注: " + string.Join(" | ", kept.Select(a => a.ToString())));

        var dropped = all.Where(a => !kept.Contains(a)).ToList();
        _out.WriteLine("被剔除的: " + string.Join(" | ", dropped.Select(a => a.ToString())));

        Assert.Equal(2, kept.Count);
        Assert.Single(dropped);
        Assert.Equal("箭头", dropped[0].Kind);   // 被剔的正是被盖住中心的那个
        Assert.Equal(new[] { "矩形", "文字" }, kept.Select(a => a.Kind).ToArray());  // 顺序保持
    }

    [Fact]
    public void ProbeUndoRestoresErasedAnnotations()
    {
        // 真实栈：先画 3 个标注，再叠一个擦除框。
        var stack = new UndoStack<Item>();
        var rectAnn = new Item("矩形", new Rect2(10, 10, 60, 40));        // 中心 (40, 30)
        var arrowAnn = new Item("箭头", new Rect2(200, 100, 120, 30));    // 中心 (260, 115)
        var textAnn = new Item("文字", new Rect2(400, 300, 80, 28));      // 中心 (440, 314)
        stack.Push(rectAnn);
        stack.Push(arrowAnn);
        stack.Push(textAnn);

        // 擦除框作为普通标注入栈：没有新类型、没有新状态，UndoStack 一行没改。
        // 这里用 Item 模拟"擦除标注自己也占一格栈位"，区域单独存一份。
        var eraserItem = new Item("擦除框", new Rect2(230, 95, 60, 40));
        stack.Push(eraserItem);
        var erasers = new[] { EraseRegion.ForRect(230, 95, 60, 40) };

        // 烘焙前：4 步在栈里，Filter 后只剩 2 个可画的（擦除框自己也被剔除）。
        var before = stack.Snapshot();
        var bakedBefore = EraseMask.Filter(before, erasers, B);
        _out.WriteLine("撤销前 栈内步数: " + before.Count + " → Bake 实际绘制: " + bakedBefore.Count);
        _out.WriteLine("撤销前 绘制内容: " + string.Join(" | ", bakedBefore.Select(a => a.Kind)));
        Assert.Equal(2, bakedBefore.Count);                       // 矩形 + 文字
        Assert.DoesNotContain("箭头", bakedBefore.Select(a => a.Kind));

        // 撤销掉擦除：仍只弹栈顶，UndoStack 完全不动。
        var undone = stack.Undo();
        _out.WriteLine("撤销掉的栈顶: " + undone?.Kind);

        // 撤销后：擦除框不在 list 里了，于是不需要任何"恢复"逻辑，
        // 被擦掉的箭头**自动重新出现**——因为 Filter 这次没有擦除区域可传。
        var after = stack.Snapshot();
        var bakedAfter = EraseMask.Filter(after, Array.Empty<EraseRegion>(), B);
        _out.WriteLine("撤销后 栈内步数: " + after.Count + " → Bake 实际绘制: " + bakedAfter.Count);
        _out.WriteLine("撤销后 绘制内容: " + string.Join(" | ", bakedAfter.Select(a => a.Kind)));

        Assert.Equal(3, bakedAfter.Count);
        Assert.Contains("箭头", bakedAfter.Select(a => a.Kind));   // 恢复了
        Assert.Equal(new[] { "矩形", "箭头", "文字" }, bakedAfter.Select(a => a.Kind).ToArray());

        // 再重做回去：擦除框回到栈顶，箭头重新被擦掉。来回都可逆。
        var redone = stack.Redo();
        _out.WriteLine("重做回来的栈顶: " + redone?.Kind);
        var bakedRedo = EraseMask.Filter(stack.Snapshot(), erasers, B);
        _out.WriteLine("重做后 绘制内容: " + string.Join(" | ", bakedRedo.Select(a => a.Kind)));
        Assert.Equal(2, bakedRedo.Count);
        Assert.DoesNotContain("箭头", bakedRedo.Select(a => a.Kind));
    }

    [Fact]
    public void ProbePenEraserCurvedPathSelfExclusion()
    {
        // 弯曲（L 形）画笔轨迹：包围盒中心落在轨迹之外，所以"擦除自身靠被自己剔除"
        // 这条推断不成立——这也是 AnnotationRenderer 里额外 RemoveErasers 的原因。
        var path = new[] { new Vec2(10, 10), new Vec2(200, 10), new Vec2(200, 200) };
        var region = EraseRegion.ForPath(path, radius: 10);

        // L 形包围盒 (0,0)-(210,210)，中心 (105,105) 离两段轨迹都远（约 95px）。
        _out.WriteLine("L 形包围盒中心 (105,105) 在区域内? " + EraseMask.Contains(region, 105, 105));
        Assert.False(EraseMask.Contains(region, 105, 105));   // 确实是 false
        _out.WriteLine("轨迹拐角 (200,10) 在区域内? " + EraseMask.Contains(region, 200, 10));
        Assert.True(EraseMask.Contains(region, 200, 10));
    }
}

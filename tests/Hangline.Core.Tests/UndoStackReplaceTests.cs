using Hangline.Core;
using Xunit;

/// <summary>
/// UndoStack 的 Replace / RemoveAt（v0.5.0 新增，为 Select 选中系统服务）。
///
/// 核心不变量：**一次拖动 = 一步撤销**。Replace 必须是原子的，
/// 不能变成「删一个 + 加一个」那样的两步。
/// </summary>
public class UndoStackReplaceTests
{
    [Fact]
    public void Replace_只改一项_撤销一次即回到替换前()
    {
        var stack = new UndoStack<string>();
        stack.Push("箭头");
        stack.Push("矩形");
        stack.Push("文字");

        Assert.True(stack.Replace(1, "矩形(已移动)"));

        Assert.Equal(new[] { "箭头", "矩形(已移动)", "文字" }, stack.Snapshot());

        // 一次撤销就回到替换前的状态 —— 这是本设计的核心价值
        stack.Undo();
        Assert.Equal(new[] { "箭头", "矩形(已移动)" }, stack.Snapshot());
    }

    [Fact]
    public void Replace_清空重做栈()
    {
        var stack = new UndoStack<string>();
        stack.Push("A");
        stack.Push("B");
        stack.Undo();
        Assert.True(stack.CanRedo);

        stack.Replace(0, "A2");

        Assert.False(stack.CanRedo);
    }

    [Fact]
    public void Replace_下标越界_不做改动且返回false()
    {
        var stack = new UndoStack<string>();
        stack.Push("A");

        Assert.False(stack.Replace(-1, "X"));
        Assert.False(stack.Replace(1, "X"));
        Assert.Equal(new[] { "A" }, stack.Snapshot());
    }

    [Fact]
    public void Replace_空栈返回false()
    {
        var stack = new UndoStack<string>();
        Assert.False(stack.Replace(0, "X"));
        Assert.Equal(0, stack.Count);
    }

    [Fact]
    public void RemoveAt_移除中间项_不进重做栈()
    {
        var stack = new UndoStack<string>();
        stack.Push("A");
        stack.Push("B");
        stack.Push("C");

        Assert.True(stack.RemoveAt(1));
        Assert.Equal(new[] { "A", "C" }, stack.Snapshot());
        // 删除不是「可撤销的弹出」，不应进入重做栈
        Assert.False(stack.CanRedo);
    }

    [Fact]
    public void RemoveAt_下标越界_不做改动()
    {
        var stack = new UndoStack<string>();
        stack.Push("A");

        Assert.False(stack.RemoveAt(-1));
        Assert.False(stack.RemoveAt(1));
        Assert.Equal(new[] { "A" }, stack.Snapshot());
    }

    [Fact]
    public void 既有语义不变_Push后UndoRedo仍正常()
    {
        var stack = new UndoStack<string>();
        stack.Push("A");
        stack.Push("B");

        Assert.Equal("B", stack.Undo());
        Assert.Equal("B", stack.Redo());
        Assert.Equal(new[] { "A", "B" }, stack.Snapshot());
    }
}

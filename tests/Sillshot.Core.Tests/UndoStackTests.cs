using Sillshot.Core;
using Xunit;

/// <summary>
/// 标注撤销/重做的纯逻辑（v0.3.2）。
///
/// 语义：把每一步标注压进栈，Undo 回退一步、Redo 前进一步。
/// 撤销之后再压入新项会清空重做栈（标准行为，与 Word/Photoshop 一致）。
/// </summary>
public class UndoStackTests
{
    [Fact]
    public void EmptyStackHasNoUndoOrRedo()
    {
        var stack = new UndoStack<string>();
        Assert.False(stack.CanUndo);
        Assert.False(stack.CanRedo);
        Assert.Null(stack.Undo());
        Assert.Null(stack.Redo());
        Assert.Empty(stack.Snapshot());
    }

    [Fact]
    public void PushThenUndoStepsBackOneItem()
    {
        var stack = new UndoStack<string>();
        stack.Push("a");
        stack.Push("b");
        stack.Push("c");

        Assert.True(stack.CanUndo);
        Assert.Equal(new[] { "a", "b", "c" }, stack.Snapshot());

        var undone = stack.Undo();
        Assert.Equal("c", undone);
        Assert.Equal(new[] { "a", "b" }, stack.Snapshot());
        Assert.True(stack.CanUndo);
        Assert.True(stack.CanRedo);
    }

    [Fact]
    public void UndoAllThenUndoIsNoOp()
    {
        var stack = new UndoStack<string>();
        stack.Push("a");
        stack.Push("b");

        Assert.Equal("b", stack.Undo());
        Assert.Equal("a", stack.Undo());
        Assert.False(stack.CanUndo);
        Assert.Null(stack.Undo());          // 到底了，不抛异常
        Assert.Empty(stack.Snapshot());
        Assert.True(stack.CanRedo);
    }

    [Fact]
    public void RedoRestoresAfterUndo()
    {
        var stack = new UndoStack<string>();
        stack.Push("a");
        stack.Push("b");
        stack.Undo();

        var redone = stack.Redo();
        Assert.Equal("b", redone);
        Assert.Equal(new[] { "a", "b" }, stack.Snapshot());
        Assert.True(stack.CanUndo);
        Assert.False(stack.CanRedo);
    }

    [Fact]
    public void PushAfterUndoClearsRedo()
    {
        var stack = new UndoStack<string>();
        stack.Push("a");
        stack.Push("b");
        stack.Undo();                 // b 进了重做栈
        Assert.True(stack.CanRedo);

        stack.Push("c");              // 新操作 → 重做栈作废
        Assert.False(stack.CanRedo);
        Assert.Null(stack.Redo());
        Assert.Equal(new[] { "a", "c" }, stack.Snapshot());
    }

    [Fact]
    public void CapacityDropsOldest()
    {
        var stack = new UndoStack<string>(capacity: 3);
        stack.Push("1");
        stack.Push("2");
        stack.Push("3");
        stack.Push("4");              // 超过上限，丢弃最旧的 "1"

        Assert.Equal(new[] { "2", "3", "4" }, stack.Snapshot());
        Assert.Equal(3, stack.Snapshot().Count);
    }

    [Fact]
    public void CapacityClampedToOne()
    {
        var stack = new UndoStack<string>(capacity: 0);
        stack.Push("1");
        stack.Push("2");
        Assert.Single(stack.Snapshot());
        Assert.Equal(new[] { "2" }, stack.Snapshot());
    }

    [Fact]
    public void ClearResetsEverything()
    {
        var stack = new UndoStack<string>();
        stack.Push("a");
        stack.Push("b");
        stack.Undo();

        stack.Clear();
        Assert.False(stack.CanUndo);
        Assert.False(stack.CanRedo);
        Assert.Empty(stack.Snapshot());
    }

    [Fact]
    public void UndoCountReflectsStackDepth()
    {
        var stack = new UndoStack<string>();
        stack.Push("a");
        stack.Push("b");
        Assert.Equal(2, stack.Count);

        stack.Undo();
        Assert.Equal(1, stack.Count);
    }
}

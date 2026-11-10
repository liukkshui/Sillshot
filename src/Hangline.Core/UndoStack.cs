namespace Hangline.Core;

/// <summary>
/// 标注的撤销/重做栈（v0.3.2，纯逻辑，不依赖 WPF）。
///
/// 模型：一个已应用列表 + 一个重做栈。
/// - <see cref="Push"/> 追加一步，并**清空重做栈**（撤销后再做新操作会让旧分支作废，
///   与 Word/Photoshop 一致）。
/// - <see cref="Undo"/> 弹出最后一步进重做栈；<see cref="Redo"/> 反向操作。
/// - <see cref="Snapshot"/> 给渲染用，返回当前应绘制的全部步骤。
/// </summary>
/// <typeparam name="T">一步操作的类型（编辑器里是 Annotation）。</typeparam>
public sealed class UndoStack<T>
{
    /// <summary>默认保留的步数上限：够用且不会无限占内存。</summary>
    public const int DefaultCapacity = 50;

    private readonly List<T> _applied = new();
    private readonly Stack<T> _redo = new();
    private readonly int _capacity;

    public UndoStack(int capacity = DefaultCapacity)
    {
        // 容量至少 1，否则压一步就丢一步，等于没有撤销。
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>当前已应用的步数。</summary>
    public int Count => _applied.Count;

    /// <summary>是否可撤销（有已应用的步骤）。</summary>
    public bool CanUndo => _applied.Count > 0;

    /// <summary>是否可重做（有被撤销的步骤）。</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>当前应绘制的全部步骤（按加入顺序）。</summary>
    public IReadOnlyList<T> Snapshot() => _applied;

    /// <summary>
    /// 追加一步操作。会清空重做栈；超过容量时丢弃最旧的一步。
    /// </summary>
    public void Push(T item)
    {
        _applied.Add(item);
        _redo.Clear();

        while (_applied.Count > _capacity)
        {
            _applied.RemoveAt(0);
        }
    }

    /// <summary>
    /// 替换指定下标的一步（v0.5.0，为 Select 拖动移动设计）。
    ///
    /// 与 <see cref="Push"/> 的区别：这是**一次原子修改**，撤销时一步就回到替换前的状态，
    /// 不会像「删除 + 新增」那样变成两步。拖动标注时只在松手时调用一次，拖动过程中的
    /// 中间态走预览层，不进撤销栈。
    ///
    /// 会清空重做栈（与 Push 一致：撤销后再做新操作会让旧分支作废）。
    /// 下标越界时不做任何改动并返回 false。
    /// </summary>
    /// <param name="index">要替换的下标（0 起）。</param>
    /// <param name="item">替换后的新一步。</param>
    /// <returns>替换是否发生。</returns>
    public bool Replace(int index, T item)
    {
        if (index < 0 || index >= _applied.Count) return false;

        _applied[index] = item;
        _redo.Clear();
        return true;
    }

    /// <summary>
    /// 删除指定下标的一步（v0.5.0，为 Select 删除选中项设计）。
    ///
    /// 与 <see cref="Undo"/> 的区别：<see cref="Undo"/> 从尾部弹出并压入重做栈；
    /// 本方法从中间移除且**不**进重做栈——删除操作本身作为一步新历史应由调用方
    /// 另行记录，或直接作为不可撤销的编辑。
    ///
    /// 下标越界时不做任何改动并返回 false。
    /// </summary>
    public bool RemoveAt(int index)
    {
        if (index < 0 || index >= _applied.Count) return false;

        _applied.RemoveAt(index);
        _redo.Clear();
        return true;
    }

    /// <summary>

    /// 撤销最后一步，返回被撤销的那一步；栈空时返回 <c>default</c> 且不做任何改动。
    /// </summary>
    public T? Undo()
    {
        if (_applied.Count == 0) return default;

        var last = _applied[^1];
        _applied.RemoveAt(_applied.Count - 1);
        _redo.Push(last);
        return last;
    }

    /// <summary>
    /// 重做最近撤销的一步，返回该步；无可重做时返回 <c>default</c>。
    /// 重做同样受容量约束。
    /// </summary>
    public T? Redo()
    {
        if (_redo.Count == 0) return default;

        var item = _redo.Pop();
        _applied.Add(item);
        while (_applied.Count > _capacity)
        {
            _applied.RemoveAt(0);
        }
        return item;
    }

    /// <summary>清空全部状态（关闭编辑器、或整张图重做时用）。</summary>
    public void Clear()
    {
        _applied.Clear();
        _redo.Clear();
    }
}

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Media.Imaging;

namespace Hangline.Core;

public sealed class ShotStore
{
    private const int UndoDepth = 10;

    private readonly List<Shot> _shots = new();
    private readonly Stack<Shot> _undo = new();
    private readonly ReadOnlyCollection<Shot> _readOnlyShots;
    private int _maxShots;
    private TimeSpan _ttl;
    private readonly long _budget;
    private readonly IClock _clock;
    private long _bytes;
    private long _seq;

    public event EventHandler? Changed;

    /// <summary>
    /// 绳上最多保留的截图数。运行时可改（设置窗「队列上限」音箱生效）：
    /// 改小会当场淘汰到新上限，并触发一次 Changed 让条子刷新。
    /// </summary>
    public int MaxShots
    {
        get => _maxShots;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            if (value == _maxShots) return;
            _maxShots = value;
            // 改小上线：当场把超出的旧图淘汰掉；无论淘汰与否都通知观察者刷新。
            Trim();
            Raise();
        }
    }

    /// <summary>
    /// 截图自动清理时限；0 = 永不过期。运行时可改：设置新值后立即按新时限清一次在线，
    /// 并把结果通知观察者。
    /// </summary>
    public TimeSpan Ttl
    {
        get => _ttl;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            if (value == _ttl) return;
            _ttl = value;
            // 设置 0 = 改为永不过期，不需清理；改小则会当场清掉已超龄的。无论是否清到都通知。
            SweepCore();
            Raise();
        }
    }

    public ShotStore(int maxShots = 100, TimeSpan ttl = default, long memoryBudgetBytes = long.MaxValue, IClock clock = null!)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxShots, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(ttl, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(memoryBudgetBytes);
        ArgumentNullException.ThrowIfNull(clock);

        _maxShots = maxShots;
        _ttl = ttl;
        _budget = memoryBudgetBytes;
        _clock = clock;
        _readOnlyShots = _shots.AsReadOnly();
    }

    // 只读视图，调用方不能绕过事件/不变式直接改列表。
    public IReadOnlyList<Shot> Shots => _readOnlyShots;

    public Shot Add(BitmapSource image)
    {
        // 冻结图才能安全地跨线程/在渲染线程上使用；这里提前炸，比在 PegView 里炸更容易定位。
        Debug.Assert(image.IsFrozen, "ShotStore.Add 只接受冻结的 BitmapSource");
        var before = _shots.ToArray();
        var shot = new Shot { Image = image, CreatedAt = _clock.Now, Seq = ++_seq };
        _shots.Add(shot);
        _bytes += shot.ApproxBytes;
        Trim();
        // 新截图可能被预算/上限当场淘汰；只有集合真的变了才通知观察者。
        if (!_shots.SequenceEqual(before)) Raise();
        return shot;
    }

    /// <summary>
    /// 入队一条文本卡片（Kind=Text，Image 为 null）。与 Add 共享同一队列、上限与内存预算；
    /// 文本条目不占像素预算（ApproxBytes=0），仍受 MaxShots 上限约束。
    /// </summary>
    public Shot AddText(string text)
    {
        var shot = new Shot { Kind = ShotKind.Text, Text = text, CreatedAt = _clock.Now, Seq = ++_seq, Image = null! };
        _shots.Add(shot);
        Trim();
        Raise();
        return shot;
    }

    /// <summary>
    /// 清空全部条目（含钉住）与撤销栈。用于「关机清空」/「每 12 小时全清」。空时空操作不通知。
    /// </summary>
    public void RemoveAll()
    {
        if (_shots.Count == 0 && _undo.Count == 0) return;
        _shots.Clear();
        _undo.Clear();
        _bytes = 0;
        Raise();
    }

    public bool Remove(Guid id)
    {
        var shot = _shots.FirstOrDefault(s => s.Id == id);
        if (shot is null) return false;

        _shots.Remove(shot);
        _bytes -= shot.ApproxBytes;
        _undo.Push(shot);
        while (_undo.Count > UndoDepth) _undo.TrimBottom();
        Raise();
        return true;
    }

    /// <summary>
    /// 是否还有可撤销的移除。条子右端的 ↺ 按钮与托盘菜单靠它决定显示/可用，
    /// 不能再靠“试一次 Undo 看返回值”——那会把撤销栈白白弹掉。
    /// </summary>
    public bool CanUndo => _undo.Count > 0;

    public bool Undo()
    {
        if (_undo.Count == 0) return false;

        var before = _shots.ToArray();
        var shot = _undo.Pop();
        _shots.Insert(InsertIndexFor(shot), shot);
        _bytes += shot.ApproxBytes;
        Trim();
        if (!_shots.SequenceEqual(before)) Raise();
        // 诚实回报：恢复后又被 Trim 挤掉时返回 false，调用方不能当成撤销成功。
        return _shots.Contains(shot);
    }

    public void SetPinned(Guid id, bool pinned)
    {
        var shot = _shots.FirstOrDefault(s => s.Id == id);
        if (shot is null || shot.Pinned == pinned) return;

        shot.Pinned = pinned;
        Trim();
        Raise();
    }

    /// <summary>
    /// 就地替换某张图的位图（v0.3.5「编辑标注」用）。
    /// 保持 id / 创建时间 / 队龄 / 钉住状态不变 —— 用户看到的是「这张图变了」，不是「多了一张」。
    /// 文本便笺没有位图，替换无意义，返回 false。
    /// </summary>
    public bool ReplaceImage(Guid id, BitmapSource image)
    {
        Debug.Assert(image is null || image.IsFrozen, "ShotStore.ReplaceImage 只接受冻结的 BitmapSource");

        var shot = _shots.FirstOrDefault(s => s.Id == id);
        if (shot is null || shot.Kind != ShotKind.Image || image is null) return false;

        // 内存记账要按新尺寸调整，否则换大图后预算会少算、换小图会多算。
        _bytes -= shot.ApproxBytes;
        shot.SwapImageInternal(image);
        _bytes += shot.ApproxBytes;

        Trim();
        Raise();
        return true;
    }

    public void Sweep()
    {
        if (SweepCore()) Raise();
    }

    // 按当前 _ttl 清掉所有已超龄的未钉图；返回是否有删除。TTL 0 = 永不过期。
    private bool SweepCore()
    {
        if (_ttl <= TimeSpan.Zero) return false;

        var cutoff = _clock.Now - _ttl;
        var removed = false;
        for (var i = _shots.Count - 1; i >= 0; i--)
        {
            var shot = _shots[i];
            if (shot.Pinned || shot.CreatedAt >= cutoff) continue;
            _shots.RemoveAt(i);
            _bytes -= shot.ApproxBytes;
            removed = true;
        }

        return removed;
    }

    // 按 (CreatedAt, 入队序号) 找插入点：撤销要让截图回到真实队龄，而不是变成最新的一张。
    private int InsertIndexFor(Shot shot)
    {
        for (var i = 0; i < _shots.Count; i++)
        {
            var other = _shots[i];
            if (other.CreatedAt > shot.CreatedAt) return i;
            if (other.CreatedAt == shot.CreatedAt && other.Seq > shot.Seq) return i;
        }

        return _shots.Count;
    }

    private void Trim()
    {
        while (_shots.Count > _maxShots && EvictOldestUnpinned()) { }
        while (_bytes > _budget && EvictOldestUnpinned()) { }
    }

    private bool EvictOldestUnpinned()
    {
        var victim = _shots.FirstOrDefault(s => !s.Pinned);
        if (victim is null) return false;
        _shots.Remove(victim);
        _bytes -= victim.ApproxBytes;
        return true;
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);
}

internal static class StackExtensions
{
    // Stack<T> 没有 RemoveBottom；用临时栈反转
    public static void TrimBottom<T>(this Stack<T> stack)
    {
        if (stack.Count == 0) return;
        var keep = stack.ToArray(); // 栈顶在前
        stack.Clear();
        for (var i = keep.Length - 2; i >= 0; i--) stack.Push(keep[i]);
    }
}

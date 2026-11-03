using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;

namespace Sillshot.Core;

public sealed class ShotStore
{
    private const int UndoDepth = 10;

    private readonly List<Shot> _shots = new();
    private readonly Stack<UndoEntry> _undo = new();
    private readonly ReadOnlyCollection<Shot> _readOnlyShots;
    private readonly int _maxShots;
    private readonly TimeSpan _ttl;
    private readonly long _budget;
    private readonly IClock _clock;

    public event EventHandler? Changed;

    public ShotStore(int maxShots, TimeSpan ttl, long memoryBudgetBytes, IClock clock)
    {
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
        var shot = new Shot { Image = image, CreatedAt = _clock.Now };
        _shots.Add(shot);
        Trim();
        Raise();
        return shot;
    }

    public bool Remove(Guid id)
    {
        var shot = _shots.FirstOrDefault(s => s.Id == id);
        if (shot is null) return false;

        var index = _shots.IndexOf(shot);
        _shots.RemoveAt(index);
        // 记住原位置：撤销要把截图放回它原来的队龄，而不是变成最新的一张。
        _undo.Push(new UndoEntry(shot, index));
        while (_undo.Count > UndoDepth) _undo.TrimBottom();
        Raise();
        return true;
    }

    public bool Undo()
    {
        if (_undo.Count == 0) return false;

        var entry = _undo.Pop();
        _shots.Insert(Math.Clamp(entry.Index, 0, _shots.Count), entry.Shot);
        Trim();
        Raise();
        return true;
    }

    public void SetPinned(Guid id, bool pinned)
    {
        var shot = _shots.FirstOrDefault(s => s.Id == id);
        if (shot is null) return;
        shot.Pinned = pinned;
        Trim();
        Raise();
    }

    public void Sweep()
    {
        var cutoff = _clock.Now - _ttl;
        var removed = _shots.RemoveAll(s => !s.Pinned && s.CreatedAt < cutoff);
        if (removed > 0) Raise();
    }

    private void Trim()
    {
        while (_shots.Count > _maxShots)
        {
            var victim = _shots.FirstOrDefault(s => !s.Pinned);
            if (victim is null) break;
            _shots.Remove(victim);
        }

        while (_shots.Sum(s => s.ApproxBytes) > _budget)
        {
            var victim = _shots.FirstOrDefault(s => !s.Pinned);
            if (victim is null) break;
            _shots.Remove(victim);
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    private readonly record struct UndoEntry(Shot Shot, int Index);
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

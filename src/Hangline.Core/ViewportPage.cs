namespace Hangline.Core;

/// <summary>
/// 视口分页的纯逻辑辅助：把线性的条目列表切成「当前可见窗口」，并保证
/// 视口偏移不会越界。可脱离 WPF 单独测试。
///
/// 语义：一次最多看到 <see cref="VisibleCount"/> 条（1..20），超出后沿横向
/// 轮换。视口用起始下标 <see cref="Offset"/> 表示；[Offset, Offset+VisibleCount)
/// 就是当前要渲染的切片。全部条目不到一屏时退化为「都显示」。
/// </summary>
public sealed class ViewportPage
{
    private int _length;
    private int _offset;

    public ViewportPage(int visibleCount)
    {
        VisibleCount = visibleCount;
    }

    /// <summary>每屏最多显示数。由调用方（设置变化时）更新，1..20。</summary>
    public int VisibleCount { get; set; }

    /// <summary>总条数。</summary>
    public int Length => _length;

    /// <summary>视口起始下标；任何操作后都保持合法（[0, max(0, Length-VisibleCount)]）。</summary>
    public int Offset => _offset;

    /// <summary>当前视口实际首下标（与 Offset 相同，语义辅助）。</summary>
    public int Start => _offset;

    /// <summary>当前视口实际显示的条数（= min(VisibleCount, Length 剩余未被 offset 跳过的部分)）。</summary>
    public int Count => Math.Clamp(Length - _offset, 0, VisibleCount);

    /// <summary>当前视口的结束下标（开区间：最后一条 index + 1）。</summary>
    public int EndExclusive => _offset + Count;

    /// <summary>是否还有条目不在这屏里（= 可以继续滚动）。</summary>
    public bool CanScrollMore => Count < Length;

    /// <summary>设为新总长；自动把偏移 clamp 进合法范围，返回 clamp 后是否发生了回退。</summary>
    public bool SetLength(int length)
    {
        _length = Math.Max(0, length);
        var clamped = ClampOffset(_offset);
        if (clamped != _offset)
        {
            _offset = clamped;
            return true;
        }
        return false;
    }

    /// <summary>把偏移移 <paramref name="delta"/> 步（可为负）；返回 clamp 后的新偏移。</summary>
    public int ScrollBy(int delta)
    {
        _offset = ClampOffset(_offset + delta);
        return _offset;
    }

    /// <summary>
    /// 把视口移到能看见第 <paramref name="itemIndex"/> 条的位置（v0.3.6）。
    ///
    /// 用途：新图落库后自动跳过去，用户不用手动翻。
    /// 返回 true 表示**视口确实移动了**（调用方据此决定要不要重排）；
    /// 该条已经可见、索引越界、或列表为空时不动，返回 false。
    ///
    /// 定位策略：
    /// - 目标在视口左侧 → 把目标放到视口开头；
    /// - 目标在视口右侧 → 把目标放到视口末尾（仍受整体上界 clamp，不会翻过头）；
    /// - 本来就在视口内 → 不动（避免每次刷新都把用户正在看的位置顶走）。
    /// </summary>
    public bool JumpToItem(int itemIndex)
    {
        if (_length <= 0) return false;
        if (itemIndex < 0 || itemIndex >= _length) return false;

        // 已经看得见就不动。
        if (itemIndex >= _offset && itemIndex < _offset + Count) return false;

        var target = itemIndex < _offset
            ? itemIndex                              // 往左：贴到开头
            : itemIndex - VisibleCount + 1;          // 往右：贴到末尾

        var clamped = ClampOffset(target);
        if (clamped == _offset) return false;

        _offset = clamped;
        return true;
    }

    /// <summary>按当前 offset 取的切片起点（= Offset）。</summary>
    public int ClampOffset(int offset)
    {
        return ClampOffset(_length, VisibleCount, offset);
    }

    /// <summary>静态边界：offset 在 0..max(0, length-visibleCount) 之间（含）。</summary>
    public static int ClampOffset(int length, int visibleCount, int offset)
    {
        if (length <= 0) return 0;
        if (visibleCount <= 0) visibleCount = 1;
        var maxStart = Math.Max(0, length - visibleCount);
        return Math.Clamp(offset, 0, maxStart);
    }
}
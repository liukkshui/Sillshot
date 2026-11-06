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
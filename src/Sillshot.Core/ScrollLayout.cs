namespace Sillshot.Core;

/// <summary>
/// 晾衣绳横向「无极滚动」的可见窗口计算（纯逻辑，不依赖 WPF，可单测）。
///
/// 与 <see cref="ViewportPage"/> 的区别：那边是**按条目整屏翻页**（int 下标），
/// 这边是**连续像素偏移**——滚轮/拖动/触摸板都换算成 double 位移，条目跟着
/// 手指走，不存在「一次跳一整张」的限位。两侧还各多渲染 <c>overflowEachSide</c>
/// 条「溢出」条目（半张露在视口外），让滚动过程中的边缘不显得生硬。
///
/// 语义约定：
/// <list type="bullet">
/// <item>条目等宽，<see cref="ItemWidth"/> = 视口宽 / 每屏可见数（也可显式设置）。</item>
/// <item>合法偏移区间是 [0, <see cref="MaxOffset"/>]；回弹期允许短暂越界，
///   但任何入口都不会越过 <see cref="OverscrollSlack"/>。</item>
/// <item><see cref="VisibleIndices"/> 只返回真实存在的索引 0..ItemCount-1，
///   绝不返回负数或超尾索引（两端不越界）。</item>
/// </list>
/// </summary>
public sealed class ScrollLayout
{
    /// <summary>回弹期允许越过合法区间的最远距离（DIP）。松手后由 <see cref="Settle"/> 拉回。</summary>
    public const double OverscrollSlack = 48;

    /// <summary>浮点比较的容差：抵消 viewportWidth / visibleCount 除不尽时的尾差。</summary>
    private const double Epsilon = 1e-9;

    private readonly int _visibleCount;
    private readonly int _overflowEachSide;

    private int _itemCount;
    private double _viewportWidth;
    private double _itemWidth;
    private double _offset;

    /// <summary>条目宽是否已由外部显式指定（是则视口宽变化不再重算条目宽）。</summary>
    private bool _itemWidthExplicit;

    /// <param name="viewportWidth">视口宽（DIP）。条目宽由它除以 <paramref name="visibleCount"/> 推出。</param>
    /// <param name="visibleCount">一屏完整可见的条目数，至少 1。</param>
    /// <param name="overflowEachSide">视口左右各多渲染的溢出条目数，至少 0。</param>
    public ScrollLayout(double viewportWidth, int visibleCount, int overflowEachSide)
    {
        _visibleCount = Math.Max(1, visibleCount);
        _overflowEachSide = Math.Max(0, overflowEachSide);
        SetViewportWidth(viewportWidth);
    }

    /// <summary>一屏完整可见的条目数（构造后固定）。</summary>
    public int VisibleCount => _visibleCount;

    /// <summary>视口左右各多渲染的溢出条目数（构造后固定）。</summary>
    public int OverflowEachSide => _overflowEachSide;

    /// <summary>总条目数（由 <see cref="SetItemCount"/> 更新，不小于 0）。</summary>
    public int ItemCount => _itemCount;

    /// <summary>条目宽（DIP）。默认 = 视口宽 / 每屏可见数，也可用 <see cref="SetItemWidth"/> 显式指定。</summary>
    public double ItemWidth => _itemWidth;

    /// <summary>全部条目的总宽（DIP）= 条目数 × 条目宽。</summary>
    public double ContentWidth => _itemCount * _itemWidth;

    /// <summary>合法偏移上界 = max(0, 总宽 - 视口宽)。</summary>
    public double MaxOffset => Math.Max(0, ContentWidth - _viewportWidth);

    /// <summary>
    /// 当前像素偏移。合法区间 [0, <see cref="MaxOffset"/>]；回弹期可短暂落在
    /// [-<see cref="OverscrollSlack"/>, MaxOffset + <see cref="OverscrollSlack"/>]。
    /// 赋值时统一夹到含 Slack 的区间，不会更远。
    /// </summary>
    public double Offset
    {
        get => _offset;
        set => _offset = ClampWithSlack(value);
    }

    /// <summary>设定总条目数；条目变化后把偏移立即夹回合法区间（直接落位，不走回弹动画）。</summary>
    public void SetItemCount(int itemCount)
    {
        _itemCount = Math.Max(0, itemCount);
        _offset = ClampLegal(_offset);
    }

    /// <summary>设定视口宽（DIP）；未显式指定条目宽时按「视口宽 / 每屏可见数」重算，再把偏移夹回合法区间。</summary>
    public void SetViewportWidth(double viewportWidth)
    {
        _viewportWidth = Math.Max(0, viewportWidth);
        if (!_itemWidthExplicit)
        {
            _itemWidth = _viewportWidth / _visibleCount;
        }
        _offset = ClampLegal(_offset);
    }

    /// <summary>
    /// 显式指定条目宽（DIP，必须为正）；之后 <see cref="SetViewportWidth"/> 不再覆盖它。
    /// 用于条目宽由外层排版决定、不必严格等于「视口宽 / 可见数」的场景。
    /// </summary>
    public void SetItemWidth(double itemWidth)
    {
        if (!(itemWidth > 0))
        {
            return;
        }
        _itemWidthExplicit = true;
        _itemWidth = itemWidth;
        _offset = ClampLegal(_offset);
    }

    /// <summary>
    /// 按像素滚动 <paramref name="delta"/>（正数向右、负数向左）。偏移保持 double 精度
    /// （37.5 就是 37.5，不会取整到条目），只夹到含 <see cref="OverscrollSlack"/> 的区间。
    /// </summary>
    public void ScrollByPixels(double delta)
    {
        _offset = ClampWithSlack(_offset + delta);
    }

    /// <summary>
    /// 把越界偏移拉回合法区间。返回「是否发生过越界」——true 表示调用方应播放回落动画：
    /// 偏移已经归位，动画的起止值由调用方自己记（松手前的最后偏移 → 归位值）。
    /// 已经合法时直接返回 false（无需动画）。
    /// </summary>
    public bool Settle()
    {
        var settled = ClampLegal(_offset);
        if (settled == _offset)
        {
            return false;
        }
        _offset = settled;
        return true;
    }

    /// <summary>
    /// 当前偏移是否越过了合法区间（回弹期）。true 表示"松手时应该弹回"。
    /// </summary>
    public bool IsOverscrolled => _offset < 0 || _offset > MaxOffset;

    /// <summary>
    /// 越界时应该回弹到的目标位置（合法区间内的最近端点）；没越界时就是当前位置。
    ///
    /// 与 <see cref="Settle"/> 的区别：本属性**只告诉你该去哪**，不改变当前偏移，
    /// 让 UI 层能拿 (当前偏移 → 目标) 去播一段弹簧动画，而不是瞬间跳过去。
    /// </summary>
    public double ReboundTarget => ClampLegal(_offset);

    /// <summary>
    /// 当前偏移离合法位置有多远（像素）。没越界时为 0。
    /// </summary>
    public double OverscrollDistance => Math.Abs(_offset - ClampLegal(_offset));

    /// <summary>
    /// 该条目相对视口左缘的 x 坐标（DIP，可为负、可超过视口宽）。
    /// 溢出条目因此天然落在视口外；不做范围限制，索引由调用方保证。
    /// </summary>
    public double XOf(int index) => index * _itemWidth - _offset;

    /// <summary>
    /// 当前应渲染的索引表（含两侧溢出的真实条目，按 x 递增）。
    ///
    /// 主体窗口是「视口左缘所在的那一条」起 <see cref="VisibleCount"/> 条，
    /// 再向左右各扩 <see cref="OverflowEachSide"/> 条，最后裁到 0..ItemCount-1。
    /// 若显式设置的条目宽小于「视口宽 / 可见数」，右侧被视口切到的条目会补进窗口，
    /// 保证视口内一条不漏。
    ///
    /// 两端的超界槽在裁切时被丢掉，所以到最左时不含负数索引、到最右时不含超尾索引。
    /// </summary>
    public IReadOnlyList<int> VisibleIndices()
    {
        if (_itemCount <= 0 || !(_itemWidth > 0))
        {
            return Array.Empty<int>();
        }

        // 视口左缘所在条目：index = floor(offset / 条目宽)。offset 为负（回弹期）时得 -1，
        // 正好把视口左侧那张溢出条目算进来，裁到 0 后仍从第 0 条起。
        var first = (int)Math.Floor(_offset / _itemWidth + Epsilon);

        // 「完整显示」的条数：等于 min(视口宽/条目宽, VisibleCount)。
        // - 未缩窄（条目宽 = 视口宽/可见数）时 = VisibleCount，旧语义不变；
        // - 缩窄后（条目宽 = 视口宽/(可见数+溢出数)）时仍 = VisibleCount，
        //   多出来的槽位自然由两侧的 _overflowEachSide 占掉。
        var fits = (int)Math.Floor(_viewportWidth / _itemWidth + Epsilon);
        if (fits < 1) fits = 1;
        fits = Math.Min(fits, _visibleCount);

        // 两侧各多渲染 _overflowEachSide 张（半张露在屏外的溢出张）。
        var lo = Math.Max(0, first - _overflowEachSide);
        var hi = Math.Min(_itemCount - 1, first + fits - 1 + _overflowEachSide);
        if (hi < lo)
        {
            return Array.Empty<int>();
        }

        var indices = new List<int>(hi - lo + 1);
        for (var i = lo; i <= hi; i++)
        {
            indices.Add(i);
        }
        return indices;
    }

    /// <summary>夹进合法区间 [0, MaxOffset]（不含 Slack，用于条目/视口变化后的落位）。</summary>
    private double ClampLegal(double offset) => Math.Clamp(offset, 0, MaxOffset);

    /// <summary>夹进回弹允许区间 [-Slack, MaxOffset + Slack]。</summary>
    private double ClampWithSlack(double offset) =>
        Math.Clamp(offset, -OverscrollSlack, MaxOffset + OverscrollSlack);
}

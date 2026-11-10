namespace Hangline.Core;

/// <summary>
/// 选中系统的纯逻辑（v0.5.0 阶段二，对齐 Snow Shot 的 Select 工具）。
///
/// 为什么放在 Core：命中测试、包围盒合并、对齐与分布的坐标计算全部可以脱离 WPF 单测。
/// UI 层只负责「把选中的标注画上框和手柄」以及「把鼠标事件翻译成这些调用」。
///
/// 坐标系约定：一律是**原图像素坐标**，与 <see cref="Annotation"/> 的 Bounds 一致。
/// </summary>
public static class SelectionGeometry
{
    /// <summary>缩放手柄的边长（原图像素）。命中判定用它的半径做圆形近似。</summary>
    public const double HandleSize = 8.0;

    /// <summary>手柄命中半径：直径的一半再放宽一点，方便鼠标抓。</summary>
    public const double HandleHitRadius = HandleSize;

    /// <summary>点是否落在矩形内（含边界）。</summary>
    public static bool Contains(Box box, Vec2 point)
        => point.X >= box.X && point.X <= box.X + box.Width
           && point.Y >= box.Y && point.Y <= box.Y + box.Height;

    /// <summary>
    /// 点是否落在某个手柄上。
    ///
    /// 判定用**方形**（各自轴向比较）而不是圆形：手柄本身就是方形的，
    /// 鼠标抓角上的方块时按对角线距离算会漏掉方块四个角的命中。
    /// </summary>
    public static bool HitHandle(Box selectionBox, Vec2 point, SelectionHandle handle)
    {
        var centre = HandleCentre(selectionBox, handle);
        return Math.Abs(point.X - centre.X) <= HandleHitRadius
               && Math.Abs(point.Y - centre.Y) <= HandleHitRadius;
    }

    /// <summary>某个手柄在选中框上的中心点。</summary>
    public static Vec2 HandleCentre(Box box, SelectionHandle handle) => handle switch
    {
        SelectionHandle.TopLeft => new Vec2(box.X, box.Y),
        SelectionHandle.Top => new Vec2(box.X + box.Width / 2, box.Y),
        SelectionHandle.TopRight => new Vec2(box.X + box.Width, box.Y),
        SelectionHandle.Right => new Vec2(box.X + box.Width, box.Y + box.Height / 2),
        SelectionHandle.BottomRight => new Vec2(box.X + box.Width, box.Y + box.Height),
        SelectionHandle.Bottom => new Vec2(box.X + box.Width / 2, box.Y + box.Height),
        SelectionHandle.BottomLeft => new Vec2(box.X, box.Y + box.Height),
        SelectionHandle.Left => new Vec2(box.X, box.Y + box.Height / 2),
        _ => new Vec2(box.X + box.Width / 2, box.Y + box.Height / 2),
    };

    /// <summary>
    /// 把多个矩形合并成一个包围盒。
    /// 空集合返回 <see langword="null"/>（调用方据此不画选中框）。
    /// </summary>
    public static Box? Union(IReadOnlyList<Box> boxes)
    {
        if (boxes is null || boxes.Count == 0) return null;

        var minX = double.MaxValue;
        var minY = double.MaxValue;
        var maxX = double.MinValue;
        var maxY = double.MinValue;

        foreach (var b in boxes)
        {
            if (b.X < minX) minX = b.X;
            if (b.Y < minY) minY = b.Y;
            if (b.X + b.Width > maxX) maxX = b.X + b.Width;
            if (b.Y + b.Height > maxY) maxY = b.Y + b.Height;
        }

        return new Box(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>把一组盒子按某种对齐方式算出各盒的新位置。</summary>
    /// <param name="boxes">当前各盒的位置（顺序与调用方一致）。</param>
    /// <param name="alignment">对齐方式。</param>
    /// <returns>各盒的新 X/Y 偏移量（与输入同序）。</returns>
    public static IReadOnlyList<Vec2> AlignOffsets(
        IReadOnlyList<Box> boxes, SelectionAlignment alignment)
    {
        if (boxes is null || boxes.Count == 0) return Array.Empty<Vec2>();

        var bounds = Union(boxes)!.Value;
        var result = new List<Vec2>(boxes.Count);

        foreach (var b in boxes)
        {
            var dx = 0.0;
            var dy = 0.0;

            switch (alignment)
            {
                case SelectionAlignment.AlignLeft:
                    dx = bounds.X - b.X;
                    break;

                case SelectionAlignment.AlignCenterHorizontally:
                    dx = (bounds.X + bounds.Width / 2) - (b.X + b.Width / 2);
                    break;

                case SelectionAlignment.AlignRight:
                    dx = (bounds.X + bounds.Width) - (b.X + b.Width);
                    break;

                case SelectionAlignment.AlignTop:
                    dy = bounds.Y - b.Y;
                    break;

                case SelectionAlignment.AlignCenterVertically:
                    dy = (bounds.Y + bounds.Height / 2) - (b.Y + b.Height / 2);
                    break;

                case SelectionAlignment.AlignBottom:
                    dy = (bounds.Y + bounds.Height) - (b.Y + b.Height);
                    break;
            }

            result.Add(new Vec2(dx, dy));
        }

        return result;
    }

    /// <summary>
    /// 分布（等间距）的偏移量。
    ///
    /// 语义：保持两端不动，中间各项的「间隙」相等。
    /// 少于 3 项时无法分布，返回全零偏移。
    /// </summary>
    public static IReadOnlyList<Vec2> DistributeOffsets(
        IReadOnlyList<Box> boxes, bool horizontal)
    {
        if (boxes is null || boxes.Count < 3)
        {
            return boxes is null
                ? Array.Empty<Vec2>()
                : Enumerable.Repeat(new Vec2(0, 0), boxes.Count).ToArray();
        }

        // 按位置排序，但要能映射回原索引
        var order = Enumerable.Range(0, boxes.Count)
            .OrderBy(i => horizontal ? boxes[i].X : boxes[i].Y)
            .ToArray();

        var totalSpan = horizontal
            ? boxes[order[^1]].X + boxes[order[^1]].Width - boxes[order[0]].X
            : boxes[order[^1]].Y + boxes[order[^1]].Height - boxes[order[0]].Y;

        var totalSize = order.Sum(i => horizontal ? boxes[i].Width : boxes[i].Height);
        var gapCount = boxes.Count - 1;
        var gap = gapCount > 0 ? (totalSpan - totalSize) / gapCount : 0;

        var offsets = new Vec2[boxes.Count];
        var cursor = horizontal ? boxes[order[0]].X : boxes[order[0]].Y;

        foreach (var i in order)
        {
            var current = horizontal ? boxes[i].X : boxes[i].Y;
            var delta = cursor - current;

            offsets[i] = horizontal ? new Vec2(delta, 0) : new Vec2(0, delta);

            cursor += (horizontal ? boxes[i].Width : boxes[i].Height) + gap;
        }

        return offsets;
    }
}

/// <summary>选中框上的 8 个缩放手柄。</summary>
public enum SelectionHandle
{
    TopLeft = 0,
    Top = 1,
    TopRight = 2,
    Right = 3,
    BottomRight = 4,
    Bottom = 5,
    BottomLeft = 6,
    Left = 7,
}

/// <summary>
/// 层级调整方式（v0.5.0，对齐 Snow Shot 的 <c>SnowCanvasSelectionOrder</c>）。
/// </summary>
public enum SelectionOrder
{
    /// <summary>移到最底层。</summary>
    SendToBack = 0,

    /// <summary>下移一层。</summary>
    SendBackward = 1,

    /// <summary>上移一层。</summary>
    BringForward = 2,

    /// <summary>移到最顶层。</summary>
    BringToFront = 3,
}

/// <summary>
/// 对齐方式（v0.5.0，对齐 Snow Shot 的 <c>SnowCanvasSelectionAlignment</c>）。
/// 前 6 个是单维对齐，后 2 个是分布。
/// </summary>
public enum SelectionAlignment
{
    AlignLeft = 0,
    AlignCenterHorizontally = 1,
    AlignRight = 2,
    AlignTop = 3,
    AlignCenterVertically = 4,
    AlignBottom = 5,

    /// <summary>水平等间距分布。</summary>
    DistributeHorizontally = 6,

    /// <summary>垂直等间距分布。</summary>
    DistributeVertically = 7,
}

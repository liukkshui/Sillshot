namespace Sillshot.Core;

/// <summary>物理像素矩形（虚拟桌面坐标；左边或上边可以为负）。</summary>
public readonly record struct PixelRect(int Left, int Top, int Width, int Height)
{
    public int Right => Left + Width;
    public int Bottom => Top + Height;

    public bool Contains(PixelRect other) =>
        other.Left >= Left && other.Top >= Top && other.Right <= Right && other.Bottom <= Bottom;

    public override string ToString() => $"{Left},{Top} {Width}x{Height}";
}

/// <summary>
/// 一块显示器的纯几何描述：物理像素边界 + 有效缩放（1.0 = 100%）。
/// 不依赖 System.Windows.Forms，Core 单元测试可以构造任意显示器组合。
/// 约定：WPF 的 Width/Height 用 DIP（<see cref="DipWidth"/> / <see cref="DipHeight"/>），
/// 窗口外框只通过 Win32 <c>SetWindowPos</c> 使用物理像素（<see cref="PhysicalBounds"/>）。
/// </summary>
public readonly record struct ScreenGeometry
{
    public ScreenGeometry(int left, int top, int width, int height, double scale)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), "宽度必须为正");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), "高度必须为正");
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0)
            throw new ArgumentOutOfRangeException(nameof(scale), "缩放必须是正的有限值");

        Left = left;
        Top = top;
        Width = width;
        Height = height;
        Scale = scale;
    }

    public int Left { get; }
    public int Top { get; }
    public int Width { get; }
    public int Height { get; }
    public double Scale { get; }

    public PixelRect PhysicalBounds => new(Left, Top, Width, Height);

    /// <summary>整块显示器的 DIP 宽度，直接赋给 WPF <c>Window.Width</c>。</summary>
    public double DipWidth => Width / Scale;

    /// <summary>整块显示器的 DIP 高度，直接赋给 WPF <c>Window.Height</c>。</summary>
    public double DipHeight => Height / Scale;

    /// <summary>DIP 长度 → 物理像素长度，四舍五入且至少 1px。</summary>
    public int ToPhysical(double dip)
    {
        var px = dip * Scale;
        if (double.IsNaN(px) || px <= 1) return 1;
        if (px >= int.MaxValue) return int.MaxValue;
        return (int)Math.Round(px, MidpointRounding.AwayFromZero);
    }

    /// <summary>物理像素长度 → DIP 长度。</summary>
    public double ToDip(int physical) => physical / Scale;

    /// <summary>
    /// 显示器顶边、整宽的物理放置矩形，高度取 <paramref name="heightDip"/> 对应的物理像素，
    /// 并夹在显示器自身高度内：任何窗口都不会超出自己那块屏。
    /// </summary>
    public PixelRect PlacementRect(double heightDip)
    {
        var px = heightDip > 0 ? heightDip * Scale : 1;
        var h = px >= Height ? Height : Math.Max(1, (int)Math.Round(px, MidpointRounding.AwayFromZero));
        return new PixelRect(Left, Top, Width, h);
    }

    /// <summary>同一块屏的缩放变了（例如 125% → 150%），物理边界不变。</summary>
    public ScreenGeometry WithScale(double scale) => new(Left, Top, Width, Height, scale);
}

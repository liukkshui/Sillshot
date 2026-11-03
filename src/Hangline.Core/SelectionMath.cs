using System.Windows;

namespace Hangline.Core;

/// <summary>
/// 框选的纯几何运算：坐标一律用物理像素（冻结帧的像素），与 WPF 的 DIP 无关。
/// 覆盖层在鼠标边界处做 DIP→px、绘制时做 px→DIP。
/// </summary>
public static class SelectionMath
{
    public static Int32Rect Normalize(int x1, int y1, int x2, int y2)
    {
        var x = Math.Min(x1, x2);
        var y = Math.Min(y1, y2);
        return new Int32Rect(x, y, Math.Abs(x2 - x1), Math.Abs(y2 - y1));
    }

    /// <summary>把选区裁进 [0,maxWidth]×[0,maxHeight]；完全在界外时退化为零尺寸（随后被 IsUsable 拒绝）。</summary>
    public static Int32Rect Clamp(Int32Rect r, int maxWidth, int maxHeight)
    {
        var x = Math.Max(0, r.X);
        var y = Math.Max(0, r.Y);
        var right = Math.Min(maxWidth, r.X + r.Width);
        var bottom = Math.Min(maxHeight, r.Y + r.Height);
        return new Int32Rect(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }

    public static Int32Rect Square(Int32Rect r)
    {
        var side = Math.Min(r.Width, r.Height);
        return new Int32Rect(r.X, r.Y, side, side);
    }

    public static bool IsUsable(Int32Rect r) => r.Width >= 4 && r.Height >= 4;
}

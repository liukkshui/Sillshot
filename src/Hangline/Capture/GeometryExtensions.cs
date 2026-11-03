using System.Windows;
using System.Windows.Media;

namespace Hangline.Capture;

internal static class GeometryExtensions
{
    /// <summary>用 EvenOdd 填充规则在外矩形里挖一个洞（暗幕只盖住选区以外）。</summary>
    public static Geometry WithHole(this RectangleGeometry outer, Rect hole)
    {
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(outer);
        group.Children.Add(new RectangleGeometry(hole));
        return group;
    }
}

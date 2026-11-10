namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hangline.Core;

/// <summary>
/// 高亮 / 聚光灯标注（v0.4.1 Task 5）。
///
/// 语义 = **在选区之外压暗、选区保持明亮**（不是给选区涂半透明色）。
/// 实现上画的是一个「挖了洞的暗幕」：外框是整张图，洞里不填色，原图从洞里透出来。
///
/// 坐标系（这是本类最容易搞错的地方，简报原文标了 ⚠）：
/// - <see cref="Render"/> 里的外框必须正好是「这张图在画布上的显示矩形」。
///   它由**构造时记录的原图像素宽高**乘 <paramref name="s"/> 得出，
///   不用 <c>100000</c> 这种固定魔数（会画到图外），也不靠 <c>layer</c> 的布局尺寸反推
///   （未布局时 ActualWidth 是 0 或 NaN，反推会得到 NaN 矩形）。
/// - <see cref="Draw"/> 里 <paramref name="imageBounds"/> 就是原图矩形，直接用。
///
/// 所以整个可见范围都受影响，<see cref="Bounds"/> 只记洞的位置，
/// 供 <see cref="EditorOverlay"/> 判断「太小的误点」用。
/// </summary>
public sealed class SpotlightAnnotation : Annotation
{
    private readonly Rect _hole;
    private readonly bool _ellipse;
    private readonly Color _dim;
    private readonly double _opacity;

    /// <summary>原图像素宽高：<see cref="Render"/> 靠它算外框，不能靠画布布局反推。</summary>
    private readonly double _imageWidth;
    private readonly double _imageHeight;

    public SpotlightAnnotation(
        Rect hole, bool ellipse, Color dim, double opacity,
        double imageWidth, double imageHeight)
    {
        _hole = hole;
        _ellipse = ellipse;
        _dim = dim;
        _opacity = SpotlightMask.ClampOpacity(opacity);
        _imageWidth = imageWidth;
        _imageHeight = imageHeight;
    }

    public override Rect Bounds => _hole;

    /// <summary>当前暗度（供验证读取）。</summary>
    public double Opacity => _opacity;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // NaN / 0 / 负数的 scale 会让下面算出的外框变成 NaN，GeometryGroup 会抛。
        if (!(s > 0)) return;
        if (!(_imageWidth > 0) || !(_imageHeight > 0)) return;   // 不知道图多大就不画

        var outer = new Rect(ox, oy, _imageWidth * s, _imageHeight * s);
        var innerRect = new Rect(
            ox + _hole.X * s, oy + _hole.Y * s,
            _hole.Width * s, _hole.Height * s);

        var group = Group(outer, innerRect);

        var path = new System.Windows.Shapes.Path
        {
            Data = group,
            Fill = new SolidColorBrush(_dim) { Opacity = _opacity },
            IsHitTestVisible = false,
        };
        layer.Children.Add(path);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // imageBounds 就是原图矩形，直接用——这正是 R1 给 Draw 加这个参数的原因。
        if (imageBounds.Width <= 0 || imageBounds.Height <= 0) return;

        var group = Group(imageBounds, _hole);
        dc.DrawGeometry(new SolidColorBrush(_dim) { Opacity = _opacity }, null, group);
    }

    /// <summary>
    /// 外框 - 洞 的几何组。FillRule = EvenOdd 让两个子几何的重叠部分被挖空，
    /// 这就是「压暗整图、选区保持明亮」的全部实现。
    ///
    /// 洞退化（宽或高 ≤ 0）时只画外框：整张图压暗，不 attempt 画一个 NaN 矩形。
    /// </summary>
    private Geometry Group(Rect outer, Rect inner)
    {
        var group = new GeometryGroup { FillRule = FillRule.EvenOdd };
        group.Children.Add(new RectangleGeometry(outer));

        if (inner.Width > 0 && inner.Height > 0)
        {
            group.Children.Add(_ellipse
                ? new EllipseGeometry(inner)
                : new RectangleGeometry(inner));
        }
        return group;
    }

    /// <summary>
    /// 平移洞的矩形 <c>_hole</c> 的 X/Y（宽高不变），返回新实例。
    /// **外框（整张图）与 <c>_imageWidth</c> / <c>_imageHeight</c> 不动**——
    /// 压暗范围永远是全图，平移只改变"哪块保持明亮"。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new SpotlightAnnotation(
            new Rect(_hole.X + dx, _hole.Y + dy, _hole.Width, _hole.Height),
            _ellipse, _dim, _opacity, _imageWidth, _imageHeight);
}

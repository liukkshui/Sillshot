namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>形状种类（v0.4.1 Task 4）。</summary>
public enum ShapeKind
{
    Rectangle,
    Ellipse,
    Diamond,
    ThoughtBubble,
}

/// <summary>
/// 通用形状标注（矩形 / 椭圆 / 菱形 / 思考气泡），v0.4.1 Task 4。
///
/// 与既有 <see cref="RectAnnotation"/> 的关系：那个只能画圆角矩形描边，
/// 且已被既有「矩形」工具使用，**保留不动**；新工具统一走本类。
///
/// 顶点几何全部来自 Core 的 <see cref="ShapeGeometry"/>，本类只负责：
/// 预览时画到 <see cref="Canvas"/>、烘焙时画到 <see cref="DrawingContext"/>。
/// </summary>
public sealed class ShapeAnnotation : Annotation
{
    private readonly Rect _rect;
    private readonly ShapeKind _kind;
    private readonly Color _stroke;
    private readonly Color? _fill;
    private readonly double _strokeWidth;
    private readonly double _cornerRadius;

    /// <summary>
    /// 默认圆角。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasRectangleShapeStyle::cornerRadii</c> 默认 <c>{6,6,6,6}</c>（旧值 8 是错的）。
    /// </summary>
    public static readonly double DefaultCornerRadius = CornerRadii.Default.TopLeft;

    /// <summary>默认参数的编译期常量（默认参数值不能引用静态只读字段）。</summary>
    private const double DefaultCornerRadiusConstant = 6.0;

    public ShapeAnnotation(
        Rect rect, ShapeKind kind, Color stroke,
        Color? fill = null, double strokeWidth = 2, double cornerRadius = DefaultCornerRadiusConstant)
    {
        _rect = rect;
        _kind = kind;
        _stroke = stroke;
        _fill = fill;
        _strokeWidth = Math.Max(1, strokeWidth);
        _cornerRadius = Math.Max(0, cornerRadius);
    }

    public override Rect Bounds => _rect;

    /// <summary>描边（预览与烘焙共用；填充另加 25% 不透明度，避免糊住底图）。</summary>
    private Brush StrokeBrush() => BrushOf(_stroke);

    private Brush? FillBrush() =>
        _fill is null ? null : new SolidColorBrush(_fill.Value) { Opacity = 0.25 };

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局时 s 可能是 NaN / 0 / 负数：算下去 Width 会变 NaN，WPF 布局会抛。
        // !(x > 0) 而不是 x <= 0——NaN 参与比较恒为 false，只有取反才拦得住。
        if (!(s > 0)) return;

        var stroke = StrokeBrush();
        var fill = FillBrush();

        switch (_kind)
        {
            case ShapeKind.Diamond:
            {
                var pts = ShapeGeometry.Diamond(_rect.X, _rect.Y, _rect.Width, _rect.Height);
                if (pts.Count == 0) return;          // 退化矩形：不画
                var poly = new Polygon
                {
                    Stroke = stroke, StrokeThickness = _strokeWidth * s,
                    Fill = fill, IsHitTestVisible = false,
                };
                foreach (var p in pts)
                    poly.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
                layer.Children.Add(poly);
                break;
            }
            case ShapeKind.Ellipse:
            {
                var el = new Ellipse
                {
                    Width = _rect.Width * s, Height = _rect.Height * s,
                    Stroke = stroke, StrokeThickness = _strokeWidth * s,
                    Fill = fill, IsHitTestVisible = false,
                };
                Canvas.SetLeft(el, ox + _rect.X * s);
                Canvas.SetTop(el, oy + _rect.Y * s);
                layer.Children.Add(el);
                break;
            }
            case ShapeKind.ThoughtBubble:
            {
                var bubble = ShapeGeometry.ThoughtBubble(
                    _rect.X, _rect.Y, _rect.Width, _rect.Height);

                var el = new Ellipse
                {
                    Width = bubble.Ellipse.Width * s, Height = bubble.Ellipse.Height * s,
                    Stroke = stroke, StrokeThickness = _strokeWidth * s,
                    // 气泡没指定填充时给一层极淡的白，否则纯描边的气泡看不出"是个气泡"。
                    Fill = fill ?? new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(el, ox + bubble.Ellipse.X * s);
                Canvas.SetTop(el, oy + bubble.Ellipse.Y * s);
                layer.Children.Add(el);

                var tailPoly = new Polygon
                {
                    Stroke = stroke, StrokeThickness = _strokeWidth * s,
                    Fill = fill, IsHitTestVisible = false,
                };
                foreach (var p in bubble.Tail)
                    tailPoly.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
                layer.Children.Add(tailPoly);
                break;
            }
            default:
            {
                var r = new Rectangle
                {
                    Width = _rect.Width * s, Height = _rect.Height * s,
                    Stroke = stroke, StrokeThickness = _strokeWidth * s,
                    RadiusX = _cornerRadius * s, RadiusY = _cornerRadius * s,
                    Fill = fill, IsHitTestVisible = false,
                };
                Canvas.SetLeft(r, ox + _rect.X * s);
                Canvas.SetTop(r, oy + _rect.Y * s);
                layer.Children.Add(r);
                break;
            }
        }
    }

    /// <summary>
    /// 烘焙：坐标本来就是原图像素，直接画。
    /// 形状类标注只关心自己的 <see cref="_rect"/>，用不到 <paramref name="imageBounds"/>。
    /// </summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var pen = new Pen(StrokeBrush(), _strokeWidth);
        var fill = FillBrush();

        switch (_kind)
        {
            case ShapeKind.Diamond:
            {
                var pts = ShapeGeometry.Diamond(_rect.X, _rect.Y, _rect.Width, _rect.Height);
                if (pts.Count == 0) return;          // 退化矩形：不画
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    ctx.BeginFigure(new Point(pts[0].X, pts[0].Y), fill is not null, true);
                    for (var i = 1; i < pts.Count; i++)
                        ctx.LineTo(new Point(pts[i].X, pts[i].Y), true, false);
                }
                geo.Freeze();
                dc.DrawGeometry(fill, pen, geo);
                break;
            }
            case ShapeKind.Ellipse:
                dc.DrawEllipse(fill, pen,
                    new Point(_rect.X + _rect.Width / 2, _rect.Y + _rect.Height / 2),
                    _rect.Width / 2, _rect.Height / 2);
                break;
            case ShapeKind.ThoughtBubble:
            {
                var bubble = ShapeGeometry.ThoughtBubble(
                    _rect.X, _rect.Y, _rect.Width, _rect.Height);
                dc.DrawEllipse(fill, pen,
                    new Point(bubble.Ellipse.CenterX, bubble.Ellipse.CenterY),
                    bubble.Ellipse.Width / 2, bubble.Ellipse.Height / 2);
                if (bubble.Tail.Count >= 2)
                {
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(new Point(bubble.Tail[0].X, bubble.Tail[0].Y),
                            fill is not null, true);
                        for (var i = 1; i < bubble.Tail.Count; i++)
                            ctx.LineTo(new Point(bubble.Tail[i].X, bubble.Tail[i].Y), true, false);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(fill, pen, geo);
                }
                break;
            }
            default:
                dc.DrawRoundedRectangle(fill, pen, _rect, _cornerRadius, _cornerRadius);
                break;
        }
    }

    /// <summary>
    /// 平移 <c>_rect</c> 的 X/Y（宽高不变），返回新实例。
    /// 形状种类、描边色、填充色、线宽、圆角半径全部原样保留。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new ShapeAnnotation(
            new Rect(_rect.X + dx, _rect.Y + dy, _rect.Width, _rect.Height),
            _kind, _stroke, _fill, _strokeWidth, _cornerRadius);
}

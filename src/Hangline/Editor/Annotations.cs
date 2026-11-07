namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 一条标注指令（v0.3.2）。坐标一律是**原图像素坐标**，渲染时按缩放换算到画布。
///
/// 之所以用指令对象而不是直接画到图上：撤销/重做只要移动指令栈，
/// 确认时再统一烘焙，逻辑最简单且可逆。
/// </summary>
public abstract class Annotation
{
    /// <summary>该标注覆盖的像素矩形（判断"太小的误点"、以及烘焙范围用）。</summary>
    public abstract Rect Bounds { get; }

    /// <summary>画到画布上（scaleX/scaleY 把原图像素换算成画布 DIP）。</summary>
    public abstract void Render(Canvas layer, double scaleX, double scaleY);

    /// <summary>烘焙时画到 DrawingContext（坐标为原图像素）。</summary>
    public abstract void Draw(DrawingContext dc);

    protected static readonly Brush StrokeBrush = Brushes.Red;
    protected const double StrokeWidth = 3;
}

/// <summary>圆角矩形描边。</summary>
public sealed class RectAnnotation : Annotation
{
    private readonly Rect _rect;
    private readonly double _radius;

    public RectAnnotation(Rect rect, double radius = 8)
    {
        _rect = rect;
        _radius = Math.Max(0, radius);
    }

    public override Rect Bounds => _rect;

    public override void Render(Canvas layer, double sx, double sy)
    {
        var r = new Rectangle
        {
            Width = _rect.Width * sx,
            Height = _rect.Height * sy,
            Stroke = StrokeBrush,
            StrokeThickness = StrokeWidth,
            RadiusX = _radius * sx,
            RadiusY = _radius * sy,
        };
        Canvas.SetLeft(r, _rect.X * sx);
        Canvas.SetTop(r, _rect.Y * sy);
        layer.Children.Add(r);
    }

    public override void Draw(DrawingContext dc)
    {
        dc.DrawRoundedRectangle(null,
            new Pen(StrokeBrush, StrokeWidth), _rect, _radius, _radius);
    }
}

/// <summary>箭头：从起点指向终点，头部三角形用 Core 的纯几何算。</summary>
public sealed class ArrowAnnotation : Annotation
{
    private readonly Point _from;
    private readonly Point _to;

    public ArrowAnnotation(Point from, Point to)
    {
        _from = from;
        _to = to;
    }

    public override Rect Bounds
    {
        get
        {
            var r = new Rect(_from, _to);
            return new Rect(
                Math.Min(r.X, r.Right), Math.Min(r.Y, r.Bottom),
                Math.Abs(r.Width), Math.Abs(r.Height));
        }
    }

    public override void Render(Canvas layer, double sx, double sy)
    {
        var head = ArrowGeometry.Head(_from.X, _from.Y, _to.X, _to.Y,
            headLength: 16, headAngleDeg: 28);

        var line = new Line
        {
            X1 = _from.X * sx, Y1 = _from.Y * sy,
            X2 = _to.X * sx, Y2 = _to.Y * sy,
            Stroke = StrokeBrush, StrokeThickness = StrokeWidth,
        };
        layer.Children.Add(line);

        var poly = new Polygon
        {
            Fill = StrokeBrush,
        };
        foreach (var (px, py) in new[]
                 {
                     (head.TipX, head.TipY),
                     (head.Base1X, head.Base1Y),
                     (head.Base2X, head.Base2Y),
                 })
        {
            poly.Points.Add(new Point(px * sx, py * sy));
        }
        layer.Children.Add(poly);
    }

    public override void Draw(DrawingContext dc)
    {
        dc.DrawLine(new Pen(StrokeBrush, StrokeWidth), _from, _to);

        var head = ArrowGeometry.Head(_from.X, _from.Y, _to.X, _to.Y,
            headLength: 16, headAngleDeg: 28);
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(head.TipX, head.TipY), true, true);
            ctx.LineTo(new Point(head.Base1X, head.Base1Y), true, false);
            ctx.LineTo(new Point(head.Base2X, head.Base2Y), true, false);
        }
        geo.Freeze();
        dc.DrawGeometry(StrokeBrush, null, geo);
    }
}

/// <summary>自由画笔：一串点连成折线。</summary>
public sealed class StrokeAnnotation : Annotation
{
    private readonly IReadOnlyList<Vec2> _points;

    public StrokeAnnotation(IReadOnlyList<Vec2> points)
    {
        _points = StrokePoints.Simplify(points, 4.0);
    }

    public override Rect Bounds
    {
        get
        {
            if (_points.Count == 0) return Rect.Empty;
            var minX = _points.Min(p => p.X);
            var minY = _points.Min(p => p.Y);
            var maxX = _points.Max(p => p.X);
            var maxY = _points.Max(p => p.Y);
            return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        }
    }

    public override void Render(Canvas layer, double sx, double sy)
    {
        var poly = new Polyline
        {
            Stroke = StrokeBrush,
            StrokeThickness = StrokeWidth,
            StrokeLineJoin = PenLineJoin.Round,
        };
        foreach (var p in _points) poly.Points.Add(new Point(p.X * sx, p.Y * sy));
        layer.Children.Add(poly);
    }

    public override void Draw(DrawingContext dc)
    {
        if (_points.Count < 2) return;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(_points[0].X, _points[0].Y), false, false);
            for (var i = 1; i < _points.Count; i++)
            {
                ctx.LineTo(new Point(_points[i].X, _points[i].Y), true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, new Pen(StrokeBrush, StrokeWidth), geo);
    }
}

/// <summary>马赛克：把区域内的像素块化。烘焙时真的做像素化，不是盖一层灰。</summary>
public sealed class MosaicAnnotation : Annotation
{
    private readonly Rect _rect;
    private readonly int _blockSize;

    public MosaicAnnotation(Rect rect, int blockSize = 9)
    {
        _rect = rect;
        _blockSize = Math.Max(2, blockSize);
    }

    public override Rect Bounds => _rect;

    /// <summary>画布上的预览只给个半透明灰块（真正像素化在烘焙时做）。</summary>
    public override void Render(Canvas layer, double sx, double sy)
    {
        var r = new Rectangle
        {
            Width = _rect.Width * sx,
            Height = _rect.Height * sy,
            Fill = new SolidColorBrush(Color.FromArgb(0x55, 0x90, 0x90, 0x90)),
            Stroke = Brushes.Gray,
            StrokeThickness = 1,
        };
        Canvas.SetLeft(r, _rect.X * sx);
        Canvas.SetTop(r, _rect.Y * sy);
        layer.Children.Add(r);
    }

    /// <summary>
    /// 烘焙阶段的重活由 <see cref="AnnotationRenderer"/> 统一处理（它需要原图像素），
    /// 这里不直接画任何东西。
    /// </summary>
    public override void Draw(DrawingContext dc)
    {
        // 像素化需要读到原图，不在这个纯绘制接口里做。
    }

    public Rect Area => _rect;
    public int BlockSize => _blockSize;
}

/// <summary>文字标注。</summary>
public sealed class TextAnnotation : Annotation
{
    private readonly string _text;
    private readonly double _x;
    private readonly double _y;
    private readonly double _fontSize;

    public TextAnnotation(string text, double x, double y, double fontSize = 20)
    {
        _text = text;
        _x = x;
        _y = y;
        _fontSize = fontSize;
    }

    public override Rect Bounds => new(_x, _y, Math.Max(1, _text.Length * _fontSize * 0.6), _fontSize * 1.4);

    public override void Render(Canvas layer, double sx, double sy)
    {
        var tb = new TextBlock
        {
            Text = _text,
            Foreground = StrokeBrush,
            FontSize = _fontSize * sy,
            FontWeight = FontWeights.Bold,
        };
        Canvas.SetLeft(tb, _x * sx);
        Canvas.SetTop(tb, _y * sy);
        layer.Children.Add(tb);
    }

    public override void Draw(DrawingContext dc)
    {
        var ft = new FormattedText(
            _text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei"),
            _fontSize,
            StrokeBrush,
            1.0);
        dc.DrawText(ft, new Point(_x, _y));
    }
}

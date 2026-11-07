namespace Sillshot.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Sillshot.Core;

/// <summary>
/// 一条标注指令（v0.3.2 微信风格）。坐标一律是**原图像素坐标**，
/// 渲染时按图片在画布上的显示矩形与缩放换算。
 ///
/// 之所以用指令对象而不是直接画到图上：撤销/重做只要移动指令栈，
/// 确认时再统一烘焙，逻辑最简单且可逆。
/// </summary>
public abstract class Annotation
{
    /// <summary>该标注覆盖的像素矩形（判断"太小的误点"、以及烘焙范围用）。</summary>
    public abstract Rect Bounds { get; }

    /// <summary>画到画布上（原点 + 缩放把原图坐标换算到画布坐标）。</summary>
    public abstract void Render(Canvas layer, double originX, double originY, double scale);

    /// <summary>
    /// 烘焙时画到 DrawingContext（坐标为原图像素）。
    ///
    /// <paramref name="imageBounds"/> 是整张原图在**原图像素坐标**下的矩形
    /// <c>(0, 0, PixelWidth, PixelHeight)</c>。多数标注（线、形状、文字、序号）用不到它，
    /// 但「压暗整图、区域内挖洞」这类标注（高亮 / 聚光灯）必须知道图像边界——
    /// 否则只能猜一个足够大的固定画布，画到图外就看不见，或者不小心压到图外。
    /// </summary>
    public abstract void Draw(DrawingContext dc, Rect imageBounds);

    protected static Brush BrushOf(Color c) => new SolidColorBrush(c);
}

/// <summary>圆角矩形描边。</summary>
public sealed class RectAnnotation : Annotation
{
    private readonly Rect _rect;
    private readonly double _radius;
    private readonly Color _color;

    public RectAnnotation(Rect rect, Color color, double radius = 8)
    {
        _rect = rect;
        _color = color;
        _radius = Math.Max(0, radius);
    }

    public override Rect Bounds => _rect;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        var r = new Rectangle
        {
            Width = _rect.Width * s,
            Height = _rect.Height * s,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, 3 * s),
            RadiusX = _radius * s,
            RadiusY = _radius * s,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(r, ox + _rect.X * s);
        Canvas.SetTop(r, oy + _rect.Y * s);
        layer.Children.Add(r);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        dc.DrawRoundedRectangle(null,
            new Pen(BrushOf(_color), 3), _rect, _radius, _radius);
    }
}

/// <summary>箭头：从起点指向终点，头部三角形用 Core 的纯几何算。</summary>
public sealed class ArrowAnnotation : Annotation
{
    private readonly Point _from;
    private readonly Point _to;
    private readonly Color _color;

    public ArrowAnnotation(Point from, Point to, Color color)
    {
        _from = from;
        _to = to;
        _color = color;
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

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        var head = ArrowGeometry.Head(_from.X, _from.Y, _to.X, _to.Y,
            headLength: 16, headAngleDeg: 28);

        var line = new Line
        {
            X1 = ox + _from.X * s, Y1 = oy + _from.Y * s,
            X2 = ox + _to.X * s, Y2 = oy + _to.Y * s,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, 3 * s),
            IsHitTestVisible = false,
        };
        layer.Children.Add(line);

        var poly = new Polygon { Fill = BrushOf(_color), IsHitTestVisible = false };
        foreach (var (px, py) in new[]
                 {
                     (head.TipX, head.TipY),
                     (head.Base1X, head.Base1Y),
                     (head.Base2X, head.Base2Y),
                 })
        {
            poly.Points.Add(new Point(ox + px * s, oy + py * s));
        }
        layer.Children.Add(poly);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        dc.DrawLine(new Pen(BrushOf(_color), 3), _from, _to);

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
        dc.DrawGeometry(BrushOf(_color), null, geo);
    }
}

/// <summary>自由画笔：一串点连成折线。</summary>
public sealed class StrokeAnnotation : Annotation
{
    private readonly IReadOnlyList<Vec2> _points;
    private readonly Color _color;

    public StrokeAnnotation(IReadOnlyList<Vec2> points, Color color)
    {
        _points = StrokePoints.Simplify(points, 4.0);
        _color = color;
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

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        var poly = new Polyline
        {
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, 3 * s),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in _points) poly.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        layer.Children.Add(poly);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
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
        dc.DrawGeometry(null, new Pen(BrushOf(_color), 3), geo);
    }
}

/// <summary>
/// 涂抹式马赛克（微信风格）：记录涂抹轨迹 + 笔刷半径，
/// 烘焙时按轨迹把覆盖到的块真的像素化。
/// </summary>
public sealed class MosaicAnnotation : Annotation
{
    private readonly IReadOnlyList<Vec2> _path;
    private readonly double _radius;
    private readonly int _blockSize;

    public MosaicAnnotation(IReadOnlyList<Vec2> path, double radius, int blockSize = 9)
    {
        _path = path;
        _radius = Math.Max(2, radius);
        _blockSize = Math.Max(2, blockSize);
    }

    public override Rect Bounds
    {
        get
        {
            var b = MosaicBrush.ComputeTiles(_path, _radius, _blockSize).Bounds;
            return new Rect(b.X, b.Y, Math.Max(1, b.Width), Math.Max(1, b.Height));
        }
    }

    /// <summary>预览：把覆盖到的块盖成半透明灰，让用户看到涂到哪了。</summary>
    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        var brush = MosaicBrush.ComputeTiles(_path, _radius, _blockSize);
        foreach (var t in brush.Tiles)
        {
            var r = new Rectangle
            {
                Width = t.Width * s,
                Height = t.Height * s,
                Fill = new SolidColorBrush(Color.FromArgb(0x99, 0x88, 0x88, 0x88)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(r, ox + t.X * s);
            Canvas.SetTop(r, oy + t.Y * s);
            layer.Children.Add(r);
        }
    }

    /// <summary>像素化在烘焙阶段由 AnnotationRenderer 统一处理（它需要原图）。</summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // 空实现：见 AnnotationRenderer.PixelateBrush。
    }

    public IReadOnlyList<Vec2> Path => _path;
    public double Radius => _radius;
    public int BlockSize => _blockSize;
}

/// <summary>
/// 文字标注。
///
/// v0.4.1 Task 8 增强：字号可变（工具条 A- / A+ 从 <see cref="FontSize"/> 读当前值）、
/// 可切粗体、可换字体。**新增的三个都是可选参数**，既有三参/四参调用行为不变。
/// </summary>
public sealed class TextAnnotation : Annotation
{
    /// <summary>字号下限（与工具条 A- 的夹取范围一致）。</summary>
    public const double MinFontSize = 12;

    /// <summary>字号上限（与工具条 A+ 的夹取范围一致）。</summary>
    public const double MaxFontSize = 48;

    /// <summary>默认字体：微软雅黑（既有行为写死的就是它）。</summary>
    public const string DefaultFontFamily = "Microsoft YaHei";

    private readonly string _text;
    private readonly double _x;
    private readonly double _y;
    private readonly double _fontSize;
    private readonly Color _color;
    private readonly bool _bold;
    private readonly string _fontFamily;

    public TextAnnotation(
        string text, double x, double y,
        double fontSize = 20, Color? color = null,
        bool bold = true, string fontFamily = DefaultFontFamily)
    {
        _text = text;
        _x = x;
        _y = y;
        _fontSize = fontSize;
        _color = color ?? Color.FromRgb(0xED, 0x4B, 0x4B);
        _bold = bold;
        // 空字体名会让 Typeface 退化成系统默认字体，但预览的 TextBlock 会静默用默认值，
        // 两边不一致；这里统一收回默认值，保证预览与烘焙同源。
        _fontFamily = string.IsNullOrWhiteSpace(fontFamily) ? DefaultFontFamily : fontFamily;
    }

    /// <summary>
    /// 覆盖矩形（**估算法**，不是真实文本度量）。
    ///
    /// ⚠ v0.4.1 Task 8 明确**不动这个公式**：编辑器用它判断"太小的误点要不要丢弃"
    /// （<c>PushIfMeaningful</c> 里的 <c>Bounds.Width &lt; 3</c>），改了会让别的工具的
    /// 丢弃判据跟着变。字号/粗体/字体的增强**不参与**这个估算，属于有意为之。
    /// </summary>
    public override Rect Bounds =>
        new(_x, _y, Math.Max(1, _text.Length * _fontSize * 0.6), _fontSize * 1.4);

    /// <summary>当前字号（工具条 A- / A+ 显示与夹取用）。</summary>
    public int FontSize => (int)Math.Round(_fontSize);

    /// <summary>是否粗体（供验证读取）。</summary>
    public bool Bold => _bold;

    /// <summary>字体名（供验证读取）。</summary>
    public string FontFamily => _fontFamily;

    /// <summary>与 <see cref="_bold"/> 对应的 WPF 字重。</summary>
    private FontWeight Weight => _bold ? FontWeights.Bold : FontWeights.Normal;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局（或截图异常）时 s 可能是 NaN / 0 / 负数：
        // `Math.Max(8, NaN)` 返回 NaN，直接赋给 FontSize 会抛 ArgumentException（Task 8 探针实测）。
        // 用 !(x > 0) 而不是 x <= 0：NaN 参与任何比较都是 false，只有取反才拦得住它。
        if (!(s > 0)) return;

        var tb = new TextBlock
        {
            Text = _text,
            Foreground = BrushOf(_color),
            FontSize = Math.Max(8, _fontSize * s),
            FontWeight = Weight,
            FontFamily = new FontFamily(_fontFamily),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(tb, ox + _x * s);
        Canvas.SetTop(tb, oy + _y * s);
        layer.Children.Add(tb);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var ft = new FormattedText(
            _text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(_fontFamily), FontStyles.Normal, Weight, FontStretches.Normal),
            // 字号 <=0 / NaN 时 FormattedText 会抛 ArgumentOutOfRangeException（Task 8 探针实测）。
            // 只在这里兜底，**不动 _fontSize 字段**——Bounds 的估算公式必须保持原样。
            !(_fontSize > 0) || double.IsNaN(_fontSize) ? MinFontSize : _fontSize,
            BrushOf(_color),
            1.0);
        dc.DrawText(ft, new Point(_x, _y));
    }
}

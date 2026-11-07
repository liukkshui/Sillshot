namespace Sillshot.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Sillshot.Core;

/// <summary>序号徽章的形状（参考 Snow Shot 的 SnowCanvasSerialNumberType）。</summary>
public enum BadgeShape
{
    OutlinedCircle,   // 描边圆
    SolidCircle,      // 实心圆
    OutlinedSquare,   // 描边方
    SolidSquare,      // 实心方
}

/// <summary>
/// 序号标注（v0.4.1）：在指定位置画一个带编号的徽章。
///
/// 编号由编辑器维护（扫描栈内已有序号取 Max+1），不是在标注自己里算的——
/// 这样「撤销后再新增」也不会和既有徽章重号（见计划 Ruling R5）。
/// </summary>
public sealed class SerialNumberAnnotation : Annotation
{
    private readonly long _number;
    private readonly double _centerX;
    private readonly double _centerY;
    private readonly BadgeShape _shape;
    private readonly Color _color;
    private readonly double _diameter;

    public SerialNumberAnnotation(
        long number, double centerX, double centerY,
        BadgeShape shape, Color color, double diameter = 28)
    {
        _number = number;
        _centerX = centerX;
        _centerY = centerY;
        _shape = shape;
        _color = color;
        _diameter = Math.Max(12, diameter);
    }

    /// <summary>该徽章的序号（编辑器靠它扫栈取 Max+1）。</summary>
    public long Number => _number;

    public override Rect Bounds => new(
        _centerX - _diameter / 2, _centerY - _diameter / 2, _diameter, _diameter);

    public override void Render(Canvas layer, double ox, double oy, double scale)
    {
        var size = _diameter * scale;
        var left = ox + _centerX * scale - size / 2;
        var top = oy + _centerY * scale - size / 2;

        // 底：描边 or 实心
        Shape badge = _shape is BadgeShape.OutlinedCircle or BadgeShape.SolidCircle
            ? new Ellipse()
            : new Rectangle { RadiusX = size * 0.15, RadiusY = size * 0.15 };

        var solid = _shape is BadgeShape.SolidCircle or BadgeShape.SolidSquare;
        badge.Width = size;
        badge.Height = size;
        badge.Fill = solid ? BrushOf(_color) : new SolidColorBrush(Color.FromArgb(0x22, _color.R, _color.G, _color.B));
        badge.Stroke = BrushOf(_color);
        badge.StrokeThickness = Math.Max(1, 2 * scale);
        badge.IsHitTestVisible = false;
        Canvas.SetLeft(badge, left);
        Canvas.SetTop(badge, top);
        layer.Children.Add(badge);

        // 数字
        var text = new TextBlock
        {
            Text = SerialNumberFormat.ToText(_number, NumericStyle.Arabic),
            Foreground = solid ? Brushes.White : BrushOf(_color),
            FontSize = Math.Max(8, size * 0.5),
            FontWeight = FontWeights.Bold,
            IsHitTestVisible = false,
            Width = size,
            TextAlignment = TextAlignment.Center,
        };
        Canvas.SetLeft(text, left);
        Canvas.SetTop(text, top + size * 0.22);
        layer.Children.Add(text);
    }

    public override void Draw(DrawingContext dc)
    {
        var r = _diameter / 2;
        var rect = new Rect(_centerX - r, _centerY - r, _diameter, _diameter);
        var solid = _shape is BadgeShape.SolidCircle or BadgeShape.SolidSquare;

        var pen = new Pen(BrushOf(_color), 2);
        var fill = solid
            ? BrushOf(_color)
            : new SolidColorBrush(Color.FromArgb(0x22, _color.R, _color.G, _color.B));

        if (_shape is BadgeShape.OutlinedCircle or BadgeShape.SolidCircle)
            dc.DrawEllipse(fill, pen, new Point(_centerX, _centerY), r, r);
        else
            dc.DrawRoundedRectangle(fill, pen, rect, _diameter * 0.15, _diameter * 0.15);

        var ft = new FormattedText(
            SerialNumberFormat.ToText(_number, NumericStyle.Arabic),
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei"),
            _diameter * 0.5,
            solid ? Brushes.White : BrushOf(_color), 1.0);

        dc.DrawText(ft, new Point(
            _centerX - ft.Width / 2,
            _centerY - ft.Height / 2));
    }
}

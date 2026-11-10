namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>括号包注的方向（v0.4.1 Task 8）。</summary>
public enum BracketOrientation
{
    /// <summary>竖直括注：左右两侧各一个「⌐」，括住上下方向的一段内容（像 `[ ]`）。</summary>
    Vertical,

    /// <summary>水平括注：上下两侧各一个「⌐」，括住左右方向的一段内容。</summary>
    Horizontal,
}

/// <summary>
/// 括号包注（v0.4.1 Task 8）：在矩形两侧各画一个向内的「⌐」把一段内容括住。
///
/// 所有点位来自 Core 的 <see cref="BracketGeometry"/>（纯逻辑、可单测），
/// 本类只负责把 4+4 个点连成两条折线，**不在这里算任何坐标**。
/// </summary>
public sealed class BracketAnnotation : Annotation
{
    /// <summary>
    /// 描边宽度（原图像素）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasBracketStyle::strokeWidth</c> 默认 2.0。
    /// </summary>
    private const double StrokeWidthPx = 2;

    /// <summary>
    /// 默认描边色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasBracketStyle::stroke</c> 默认 <c>#F5222D</c>。
    /// </summary>
    public static readonly Color DefaultStrokeColor = Color.FromRgb(0xF5, 0x22, 0x2D);

    private readonly Rect _rect;
    private readonly BracketOrientation _orientation;
    private readonly Color _color;
    private readonly double _armRatio;

    /// <param name="color">描边色；<c>null</c> 时用源码默认 <c>#F5222D</c>。</param>
    public BracketAnnotation(
        Rect rect, BracketOrientation orientation, Color? color = null,
        double armRatio = BracketGeometry.DefaultArmRatio)
    {
        _rect = rect;
        _orientation = orientation;
        _color = color ?? DefaultStrokeColor;
        _armRatio = armRatio;
    }

    /// <summary>被括住的矩形（供验证读取）。</summary>
    public Rect Rect => _rect;

    /// <summary>括注方向（供验证读取）。</summary>
    public BracketOrientation Orientation => _orientation;

    public override Rect Bounds => _rect;

    /// <summary>按方向取 Core 算出的那一对折线。</summary>
    private BracketPair Pair() => _orientation == BracketOrientation.Vertical
        ? BracketGeometry.Vertical(_rect.X, _rect.Y, _rect.Width, _rect.Height, _armRatio)
        : BracketGeometry.Horizontal(_rect.X, _rect.Y, _rect.Width, _rect.Height, _armRatio);

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局时 s 可能是 NaN / 0 / 负数，算下去坐标会变 NaN。
        // 用 !(x > 0) 而不是 x <= 0：NaN 参与任何比较都是 false，只有取反才拦得住它。
        if (!(s > 0)) return;

        var pair = Pair();
        AddPolyline(layer, pair.First, ox, oy, s);
        AddPolyline(layer, pair.Second, ox, oy, s);
    }

    private void AddPolyline(Canvas layer, IReadOnlyList<Vec2> points, double ox, double oy, double s)
    {
        // 退化矩形返回空序列：跳过绘制（Polyline 一个点都不加会画成空路径，这里直接不建）。
        if (points.Count < 2) return;

        var poly = new Polyline
        {
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, StrokeWidthPx * s),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in points) poly.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        layer.Children.Add(poly);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var pair = Pair();
        DrawPolyline(dc, pair.First);
        DrawPolyline(dc, pair.Second);
    }

    private void DrawPolyline(DrawingContext dc, IReadOnlyList<Vec2> points)
    {
        if (points.Count < 2) return;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            // 括号是**开放折线**：不闭合、不填充，否则首尾相连会变成一个歪斜的方框。
            ctx.BeginFigure(new Point(points[0].X, points[0].Y), false, false);
            for (var i = 1; i < points.Count; i++)
            {
                ctx.LineTo(new Point(points[i].X, points[i].Y), true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, new Pen(BrushOf(_color), StrokeWidthPx), geo);
    }

    /// <summary>
    /// 平移 <c>_rect</c> 的 X/Y（宽高不变），返回新实例。
    /// 括注方向与臂长比例不变，4+4 个点位由 Core 按新矩形重算。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new BracketAnnotation(
            new Rect(_rect.X + dx, _rect.Y + dy, _rect.Width, _rect.Height),
            _orientation, _color, _armRatio);
}

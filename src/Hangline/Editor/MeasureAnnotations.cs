namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 测距 / 测角标注（v0.4.1 Task 9）。
///
/// 数值与标签位置全部来自 Core 的 <see cref="Measurement"/>（纯逻辑、可单测），
/// 本文件只负责把结果画到 <see cref="Canvas"/>（预览）和 <see cref="DrawingContext"/>（烘焙），
/// **不在这里算任何坐标**。
///
/// **预览与烘焙的一致性**（沿用 <see cref="SerialNumberAnnotation"/> 的 Ruling）：
/// <see cref="Annotation.Draw"/> 画在**原图像素**坐标系，是唯一真相；
/// 预览用同一份几何 + 一层「平移 + 等比缩放」变换，两边的线宽/字号比例不可能漂移。
/// </summary>
public sealed class DistanceAnnotation : Annotation
{
    /// <summary>
    /// 描边宽度（原图像素）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasDistanceStyle::strokeWidth</c> 默认 2.0（旧值 3 是错的）。
    /// </summary>
    private const double StrokeWidthPx = 2;

    /// <summary>标签字号（原图像素）。</summary>
    private const double LabelFontSizePx = 16;

    /// <summary>
    /// 端点短横线的半长（原图像素）。
    ///
    /// **v0.5.0 对齐说明**：源码 <c>SnowCanvasDistanceStyle::endpointStyle</c> 默认
    /// <c>Bar</c>（垂直短横线），本项目画的正是垂直短横线，**语义已一致，无源码改动**。
    /// 源码 <c>endpointScale</c> 默认 1.0；本常量 5 是「半长」，与线宽 2 的比例画出来
    /// 就是 Bar 的观感，不另立枚举（枚举属阶段二 scope）。
    /// </summary>
    private const double TickHalfLengthPx = 5;

    /// <summary>覆盖范围外扩量（简报指定 20px，给标签和端点让位）。</summary>
    private const double BoundsPadding = 20;

    private readonly Point _from;
    private readonly Point _to;
    private readonly Color _color;
    private readonly DistanceUnit _unit;
    private readonly int _decimals;

    /// <summary>
    /// 默认描边色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasDistanceStyle::stroke</c> 默认 <c>#F5222D</c>。
    /// </summary>
    public static readonly Color DefaultStrokeColor = Color.FromRgb(0xF5, 0x22, 0x2D);

    /// <summary>
    /// <paramref name="color"/>：<c>null</c> 时用源码默认 <c>#F5222D</c>。
    /// <paramref name="unit"/>：**v0.5.0 对齐 Snow Shot**，默认 <see cref="DistanceUnit.Cm"/>
    /// （源码 <c>SnowCanvasDistanceStyle::unit</c>；旧值 <see cref="DistanceUnit.Px"/> 是错的）。
    /// <paramref name="decimals"/>：源码 <c>decimalPlaces</c> 默认 0，所以这里默认 0
    /// 而不是「按单位自动」的 -1。
    /// </summary>
    public DistanceAnnotation(
        Point from, Point to, Color? color = null,
        DistanceUnit unit = DistanceUnit.Cm, int decimals = 0)
    {
        _from = from;
        _to = to;
        _color = color ?? DefaultStrokeColor;
        _unit = unit;
        _decimals = decimals;
    }

    /// <summary>起点（供验证读取）。</summary>
    public Point From => _from;

    /// <summary>终点（供验证读取）。</summary>
    public Point To => _to;

    /// <summary>当前单位（供验证读取）。</summary>
    public DistanceUnit Unit => _unit;

    /// <summary>像素长度（原始测量值，标签文案由它换算）。</summary>
    public double LengthPx => Measurement.Distance(
        new Vec2(_from.X, _from.Y), new Vec2(_to.X, _to.Y));

    /// <summary>已格式化好的标签文案，例："152 px"、"2.54 cm"。</summary>
    public string Label => Measurement.DistanceLabel(LengthPx, _unit, _decimals);

    /// <summary>标签锚点（原图像素）+ 对齐方式，来自 Core。</summary>
    public LabelAnchor Anchor() => Measurement.DistanceLabelAnchor(
        new Vec2(_from.X, _from.Y), new Vec2(_to.X, _to.Y));

    /// <summary>
    /// 覆盖范围 = 两端点外扩 20px 的框。**必须**把标签算进去：
    /// 只报线段的话，竖直短线段（宽度 0）会被 <c>PushIfMeaningful</c> 的
    /// 「太小的误点」判据丢掉，而且烘焙范围也会把标签裁掉。
    /// </summary>
    public override Rect Bounds
    {
        get
        {
            var minX = Math.Min(_from.X, _to.X) - BoundsPadding;
            var minY = Math.Min(_from.Y, _to.Y) - BoundsPadding;
            var maxX = Math.Max(_from.X, _to.X) + BoundsPadding;
            var maxY = Math.Max(_from.Y, _to.Y) + BoundsPadding;

            // 竖直线段宽度为 0：外扩 40px 后仍有面积，判据过得去；这里再兜一层 Math.Max(1,…)。
            return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        }
    }

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局（或截图异常）时 s 可能是 NaN / 0 / 负数，算下去字号/坐标会变 NaN。
        // 用 !(x > 0) 而不是 x <= 0：NaN 参与任何比较都是 false，只有取反才拦得住它。
        if (!(s > 0)) return;

        var line = new Line
        {
            X1 = ox + _from.X * s, Y1 = oy + _from.Y * s,
            X2 = ox + _to.X * s, Y2 = oy + _to.Y * s,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, StrokeWidthPx * s),
            IsHitTestVisible = false,
        };
        layer.Children.Add(line);

        AddTick(layer, _from, ox, oy, s);
        AddTick(layer, _to, ox, oy, s);
        AddLabel(layer, ox, oy, s);
    }

    /// <summary>端点处一条垂直于线段的短横线（长度是原图像素，跟着缩放走）。</summary>
    private void AddTick(Canvas layer, Point p, double ox, double oy, double s)
    {
        var dx = _to.X - _from.X;
        var dy = _to.Y - _from.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (!(len > 1e-9)) return;   // 零长线段没有"垂直方向"，跳过端点横线

        // 法向量（顺时针转 90°），按原图像素长度。
        var nx = -dy / len * TickHalfLengthPx;
        var ny = dx / len * TickHalfLengthPx;

        var tick = new Line
        {
            X1 = ox + (p.X + nx) * s, Y1 = oy + (p.Y + ny) * s,
            X2 = ox + (p.X - nx) * s, Y2 = oy + (p.Y - ny) * s,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, StrokeWidthPx * s),
            IsHitTestVisible = false,
        };
        layer.Children.Add(tick);
    }

    private void AddLabel(Canvas layer, double ox, double oy, double s)
    {
        var anchor = Anchor();
        var text = Label;
        // 文字尺寸按**原图像素**估算（0.6×字号是一个字符的平均宽度），
        // 与 Draw 里的 FormattedText 真实度量会有微小差异，但锚点语义（"不挡线"）不受影响。
        var w = text.Length * LabelFontSizePx * 0.6;
        var h = LabelFontSizePx * 1.4;
        var topLeft = Measurement.LabelTopLeft(anchor, w, h);

        var tb = new TextBlock
        {
            Text = text,
            Foreground = BrushOf(_color),
            FontSize = Math.Max(8, LabelFontSizePx * s),
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Microsoft YaHei"),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(tb, ox + topLeft.X * s);
        Canvas.SetTop(tb, oy + topLeft.Y * s);
        layer.Children.Add(tb);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        dc.DrawLine(new Pen(BrushOf(_color), StrokeWidthPx), _from, _to);

        var dx = _to.X - _from.X;
        var dy = _to.Y - _from.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len > 1e-9)
        {
            var nx = -dy / len * TickHalfLengthPx;
            var ny = dx / len * TickHalfLengthPx;
            var pen = new Pen(BrushOf(_color), StrokeWidthPx);
            dc.DrawLine(pen,
                new Point(_from.X + nx, _from.Y + ny),
                new Point(_from.X - nx, _from.Y - ny));
            dc.DrawLine(pen,
                new Point(_to.X + nx, _to.Y + ny),
                new Point(_to.X - nx, _to.Y - ny));
        }

        var ft = FormatLabel();
        var topLeft = Measurement.LabelTopLeft(
            Anchor(), ft.Width, ft.Height);
        dc.DrawText(ft, new Point(topLeft.X, topLeft.Y));
    }

    /// <summary>
    /// 平移 <c>_from</c> / <c>_to</c> 两个端点，返回新实例
    /// （颜色、单位、小数位不变；长度与标签由新端点重新算出，平移本身不改变长度）。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new DistanceAnnotation(
            new Point(_from.X + dx, _from.Y + dy),
            new Point(_to.X + dx, _to.Y + dy),
            _color, _unit, _decimals);

    /// <summary>按**原图像素**字号构造标签文本。预览与烘焙共用这个度量口径。</summary>
    private FormattedText FormatLabel() => new(
        Label,
        System.Globalization.CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight,
        new Typeface(new FontFamily("Microsoft YaHei"), FontStyles.Normal,
            FontWeights.Bold, FontStretches.Normal),
        LabelFontSizePx,
        BrushOf(_color),
        1.0);
}

/// <summary>
/// 测角（v0.4.1 Task 9）：两条从共同顶点伸出的射线 + 角平分线方向的角度标签，
/// 并在靠近顶点一侧画一小段圆弧，强调"量的是哪个角"。
/// </summary>
public sealed class AngleAnnotation : Annotation
{
    /// <summary>
    /// 描边宽度（原图像素）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasAngleStyle::strokeWidth</c> 默认 2.0（旧值 3 是错的）。
    /// </summary>
    private const double StrokeWidthPx = 2;

    /// <summary>标签字号（原图像素）。</summary>
    private const double LabelFontSizePx = 16;

    /// <summary>顶点处圆弧的半径（原图像素）。</summary>
    private const double ArcRadiusPx = 24;

    /// <summary>覆盖范围外扩量（给标签让位）。</summary>
    private const double BoundsPadding = 40;

    private readonly Point _vertex;
    private readonly Point _a;
    private readonly Point _b;
    private readonly Color _color;
    private readonly AngleUnit _unit;
    private readonly int _decimals;

    /// <summary>
    /// 默认描边色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasAngleStyle::stroke</c> 默认 <c>#F5222D</c>。
    /// </summary>
    public static readonly Color DefaultStrokeColor = Color.FromRgb(0xF5, 0x22, 0x2D);

    /// <summary>
    /// <paramref name="color"/>：<c>null</c> 时用源码默认 <c>#F5222D</c>。
    /// <paramref name="unit"/>：源码默认 <see cref="AngleUnit.Degrees"/>（一致）。
    /// <paramref name="decimals"/>：**v0.5.0 对齐 Snow Shot**，源码
    /// <c>SnowCanvasAngleStyle::decimalPlaces</c> 默认 0（旧值 1 是错的）。
    /// </summary>
    public AngleAnnotation(
        Point vertex, Point a, Point b, Color? color = null,
        AngleUnit unit = AngleUnit.Degrees, int decimals = 0)
    {
        _vertex = vertex;
        _a = a;
        _b = b;
        _color = color ?? DefaultStrokeColor;
        _unit = unit;
        _decimals = decimals;
    }

    /// <summary>顶点（供验证读取）。</summary>
    public Point Vertex => _vertex;

    /// <summary>第一条臂的端点（供验证读取）。</summary>
    public Point A => _a;

    /// <summary>第二条臂的端点（供验证读取）。</summary>
    public Point B => _b;

    /// <summary>当前角度单位（供验证读取）。</summary>
    public AngleUnit Unit => _unit;

    /// <summary>夹角的度数（0~180，由 Core 夹取过）。</summary>
    public double Degrees => Measurement.AngleDegrees(
        new Vec2(_vertex.X, _vertex.Y),
        new Vec2(_a.X, _a.Y),
        new Vec2(_b.X, _b.Y));

    /// <summary>已格式化好的标签文案，例："90.0°"。</summary>
    public string Label => Measurement.AngleLabel(Degrees, _unit, _decimals);

    /// <summary>标签锚点（角平分线方向、距顶点 40 DIP），来自 Core。</summary>
    public LabelAnchor Anchor() => Measurement.AngleLabelAnchor(
        new Vec2(_vertex.X, _vertex.Y),
        new Vec2(_a.X, _a.Y),
        new Vec2(_b.X, _b.Y));

    /// <summary>
    /// 覆盖范围 = 三点范围外扩 <see cref="BoundsPadding"/>（标签在角平分线方向
    /// 外侧 40 DIP，外扩量必须盖得住它，否则烘焙时标签会被裁）。
    /// </summary>
    public override Rect Bounds
    {
        get
        {
            var minX = Math.Min(_vertex.X, Math.Min(_a.X, _b.X)) - BoundsPadding;
            var minY = Math.Min(_vertex.Y, Math.Min(_a.Y, _b.Y)) - BoundsPadding;
            var maxX = Math.Max(_vertex.X, Math.Max(_a.X, _b.X)) + BoundsPadding;
            var maxY = Math.Max(_vertex.Y, Math.Max(_a.Y, _b.Y)) + BoundsPadding;
            return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        }
    }

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局时 s 可能是 NaN / 0 / 负数。用 !(x > 0)：NaN 参与比较恒为 false。
        if (!(s > 0)) return;

        AddRay(layer, _vertex, _a, ox, oy, s);
        AddRay(layer, _vertex, _b, ox, oy, s);

        var arc = ArcGeometry();
        if (arc is not null)
        {
            var path = new Path
            {
                Data = arc,
                Stroke = BrushOf(_color),
                StrokeThickness = Math.Max(1.5, StrokeWidthPx * s),
                IsHitTestVisible = false,
                // 几何是原图像素坐标：先缩放再平移（与 Draw 同一份几何）。
                RenderTransform = new TransformGroup
                {
                    Children = { new ScaleTransform(s, s), new TranslateTransform(ox, oy) },
                },
            };
            layer.Children.Add(path);
        }

        AddLabel(layer, ox, oy, s);
    }

    private void AddRay(Canvas layer, Point from, Point to, double ox, double oy, double s)
    {
        var line = new Line
        {
            X1 = ox + from.X * s, Y1 = oy + from.Y * s,
            X2 = ox + to.X * s, Y2 = oy + to.Y * s,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, StrokeWidthPx * s),
            IsHitTestVisible = false,
        };
        layer.Children.Add(line);
    }

    private void AddLabel(Canvas layer, double ox, double oy, double s)
    {
        var anchor = Anchor();
        var text = Label;
        var w = text.Length * LabelFontSizePx * 0.6;
        var h = LabelFontSizePx * 1.4;
        var topLeft = Measurement.LabelTopLeft(anchor, w, h);

        var tb = new TextBlock
        {
            Text = text,
            Foreground = BrushOf(_color),
            FontSize = Math.Max(8, LabelFontSizePx * s),
            FontWeight = FontWeights.Bold,
            FontFamily = new FontFamily("Microsoft YaHei"),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(tb, ox + topLeft.X * s);
        Canvas.SetTop(tb, oy + topLeft.Y * s);
        layer.Children.Add(tb);
    }

    /// <summary>
    /// 顶点处的小圆弧（半径 <see cref="ArcRadiusPx"/>，从第一臂转到第二臂）。
    /// 任一臂长度为 0 / 夹角为 0 或 180° 时退化，返回 <c>null</c>（调用方跳过）。
    /// </summary>
    private Geometry? ArcGeometry()
    {
        var ax = _a.X - _vertex.X;
        var ay = _a.Y - _vertex.Y;
        var bx = _b.X - _vertex.X;
        var by = _b.Y - _vertex.Y;
        var lenA = Math.Sqrt(ax * ax + ay * ay);
        var lenB = Math.Sqrt(bx * bx + by * by);

        // 零臂画不出弧；极小夹角画出来只是一道糊在一起的粗线，也不画。
        if (!(lenA > 1e-9) || !(lenB > 1e-9)) return null;
        if (!(Degrees > 1e-6) || Degrees >= 180.0 - 1e-9) return null;

        // 弧半径不许超过臂长，否则弧会画到线段外面去（短臂看起来像被弧"截断"）。
        var r = Math.Min(ArcRadiusPx, Math.Min(lenA, lenB));

        var thetaA = Math.Atan2(ay, ax);
        var thetaB = Math.Atan2(by, bx);

        // 取**小于 180°** 的那个转向（与 AngleDegrees 的"夹角"语义一致）：
        // 从 thetaA 往 thetaB 走，超过 π 就改走反方向。
        var sweep = thetaB - thetaA;
        while (sweep > Math.PI) sweep -= 2 * Math.PI;
        while (sweep < -Math.PI) sweep += 2 * Math.PI;

        var start = new Point(
            _vertex.X + Math.Cos(thetaA) * r,
            _vertex.Y + Math.Sin(thetaA) * r);

        var sweepDegrees = sweep * 180.0 / Math.PI;

        // 用 ArcSegment 画：起终点在同一圆心、同一半径的圆上。
        var end = new Point(
            _vertex.X + Math.Cos(thetaA + sweep) * r,
            _vertex.Y + Math.Sin(thetaA + sweep) * r);

        // 坐标系 y 向下（WPF 默认），ArcSegment 的 SweepDirection 按视觉方向：
        // 屏幕坐标里角度增大是**顺时针**，所以正 sweep 对应 Clockwise。
        var figure = new PathFigure
        {
            StartPoint = start,
            IsClosed = false,
            IsFilled = false,
            Segments =
            {
                new ArcSegment(
                    end, new Size(r, r),
                    rotationAngle: 0,
                    isLargeArc: Math.Abs(sweepDegrees) >= 180.0,
                    sweepDirection: sweep >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                    isStroked: true),
            },
        };

        var geo = new PathGeometry();
        geo.Figures.Add(figure);
        geo.Freeze();
        return geo;
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var pen = new Pen(BrushOf(_color), StrokeWidthPx);
        dc.DrawLine(pen, _vertex, _a);
        dc.DrawLine(pen, _vertex, _b);

        var arc = ArcGeometry();
        if (arc is not null) dc.DrawGeometry(null, pen, arc);

        var ft = FormatLabel();
        var topLeft = Measurement.LabelTopLeft(Anchor(), ft.Width, ft.Height);
        dc.DrawText(ft, new Point(topLeft.X, topLeft.Y));
    }

    /// <summary>
    /// 平移 <c>_vertex</c> / <c>_a</c> / <c>_b</c> 三个点，返回新实例。
    /// 角度由三点相对位置算出，三点同位移换算出的夹角不变；颜色、单位、小数位保留。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new AngleAnnotation(
            new Point(_vertex.X + dx, _vertex.Y + dy),
            new Point(_a.X + dx, _a.Y + dy),
            new Point(_b.X + dx, _b.Y + dy),
            _color, _unit, _decimals);

    /// <summary>按**原图像素**字号构造标签文本。</summary>
    private FormattedText FormatLabel() => new(
        Label,
        System.Globalization.CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight,
        new Typeface(new FontFamily("Microsoft YaHei"), FontStyles.Normal,
            FontWeights.Bold, FontStretches.Normal),
        LabelFontSizePx,
        BrushOf(_color),
        1.0);
}

namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 对话气泡（v0.4.1 Task 8）：椭圆主体 + 一条从底部伸出的尾巴，尾巴尖指向用户给的点。
///
/// 与 <see cref="ShapeAnnotation"/> 的 <see cref="ShapeKind.ThoughtBubble"/> 的区别：
/// 思考气泡的尾巴是**三段弧线式**的「小泡泡」，用于"我在想"；对话气泡是**三角形**尾巴，
/// 用于"我说"——尾巴尖由用户拖动位置决定（<see cref="BubbleAnnotation(Rect, Point, Color, Color?)"/>
/// 的第二个参数），不再写死。
///
/// 尾巴的三点几何全部来自 Core 的 <see cref="BubbleGeometry.Tail"/>（纯逻辑、可单测），
/// 本类只负责把结果画到画布 / DrawingContext，**不在这里算任何坐标**。
/// </summary>
public sealed class BubbleAnnotation : Annotation
{
    /// <summary>
    /// 描边宽度（原图像素）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasSpeechBubbleStyle::strokeWidth</c> 默认 2.0（旧值 3 是错的）。
    /// </summary>
    private const double StrokeWidthPx = 2;

    /// <summary>
    /// 默认描边色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasSpeechBubbleStyle::stroke</c> 默认 <c>#216BA5</c>。
    /// 注意编辑器仍会显式传入当前画笔色，这个常量是<b>构造签名的默认值</b>。
    /// </summary>
    public static readonly Color DefaultStrokeColor = Color.FromRgb(0x21, 0x6B, 0xA5);

    /// <summary>没指定填充时的极淡白：纯描边的气泡看不出"是个气泡"。</summary>
    private static readonly Color DefaultFill = Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF);

    private readonly Rect _body;
    private readonly Point _tailTip;
    private readonly Color _stroke;
    private readonly Color _fill;

    /// <param name="body">椭圆主体的外接矩形（原图像素）。</param>
    /// <param name="tailTip">尾巴尖的位置（原图像素）。</param>
    /// <param name="stroke">描边颜色；<c>null</c> 时用源码默认 <c>#216BA5</c>。</param>
    /// <param name="fill">填充颜色；<c>null</c> 时用极淡白。</param>
    public BubbleAnnotation(Rect body, Point tailTip, Color? stroke = null, Color? fill = null)
    {
        _body = body;
        _tailTip = tailTip;
        _stroke = stroke ?? DefaultStrokeColor;
        _fill = fill ?? DefaultFill;
    }

    /// <summary>主体椭圆的外接矩形（供验证读取）。</summary>
    public Rect Body => _body;

    /// <summary>尾巴尖（供验证读取）。</summary>
    public Point TailTip => _tailTip;

    /// <summary>
    /// 覆盖范围 = 主体矩形与尾巴点的合并。
    ///
    /// 必须带上尾巴：只报主体的话，"拖了一条长尾巴"的气泡在
    /// <c>PushIfMeaningful</c> 的"太小就丢弃"判据里会被当成只有主体那么大，
    /// 而且烘焙范围也会把尾巴裁掉。
    /// </summary>
    public override Rect Bounds
    {
        get
        {
            var tail = BubbleGeometry.Tail(
                new Box(_body.X, _body.Y, _body.Width, _body.Height),
                new Vec2(_tailTip.X, _tailTip.Y));

            if (tail.Count == 0) return _body;

            var minX = Math.Min(_body.X, tail.Min(p => p.X));
            var minY = Math.Min(_body.Y, tail.Min(p => p.Y));
            var maxX = Math.Max(_body.Right, tail.Max(p => p.X));
            var maxY = Math.Max(_body.Bottom, tail.Max(p => p.Y));
            return new Rect(minX, minY, maxX - minX, maxY - minY);
        }
    }

    /// <summary>
    /// 主体椭圆 + 尾巴三角形合并成一个几何。两者共用同一个填充/描边，
    /// 所以合成一个 <see cref="GeometryGroup"/> 一次画完（描边不会在接缝处断开）。
    /// 退化（主体无面积 / 尾巴为空）时返回 <c>null</c>，调用方跳过绘制。
    /// </summary>
    private Geometry? BuildGeometry()
    {
        var tail = BubbleGeometry.Tail(
            new Box(_body.X, _body.Y, _body.Width, _body.Height),
            new Vec2(_tailTip.X, _tailTip.Y));
        if (tail.Count == 0) return null;

        var ellipse = new EllipseGeometry(
            new Point(_body.X + _body.Width / 2, _body.Y + _body.Height / 2),
            _body.Width / 2,
            _body.Height / 2);

        var tailGeometry = new PathGeometry();
        var figure = new PathFigure
        {
            StartPoint = new Point(tail[0].X, tail[0].Y),
            IsClosed = true,
            IsFilled = true,
        };
        for (var i = 1; i < tail.Count; i++)
        {
            figure.Segments.Add(new LineSegment(new Point(tail[i].X, tail[i].Y), true));
        }
        tailGeometry.Figures.Add(figure);

        var group = new GeometryGroup { FillRule = FillRule.Nonzero };
        group.Children.Add(ellipse);
        group.Children.Add(tailGeometry);
        group.Freeze();
        return group;
    }

    /// <summary>
    /// 预览：几何是**原图像素**坐标（与 <see cref="Draw"/> 同一份），
    /// 套一层「等比缩放 + 平移」放到画布上，因此预览与烘焙的线宽/形状比例不可能不一致。
    /// </summary>
    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局（或截图异常）时 s 可能是 NaN / 0 / 负数，算下去几何会变成 NaN。
        // 用 !(x > 0) 而不是 x <= 0：NaN 参与任何比较都是 false，只有取反才拦得住它。
        if (!(s > 0)) return;

        var geo = BuildGeometry();
        if (geo is null) return;

        var path = new Path
        {
            Data = geo,
            Stroke = BrushOf(_stroke),
            // 线宽是**原图像素**，跟着缩放走，与烘焙产物比例一致。
            StrokeThickness = StrokeWidthPx,
            Fill = new SolidColorBrush(_fill),
            IsHitTestVisible = false,
            // 先缩放（把原图像素几何缩到画布比例）再平移（移到图片显示矩形的左上角）。
            RenderTransform = new TransformGroup
            {
                Children = { new ScaleTransform(s, s), new TranslateTransform(ox, oy) },
            },
        };
        layer.Children.Add(path);
    }

    /// <summary>烘焙：坐标本来就是原图像素，直接用同一份几何画。</summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var geo = BuildGeometry();
        if (geo is null) return;
        dc.DrawGeometry(
            new SolidColorBrush(_fill),
            new Pen(BrushOf(_stroke), StrokeWidthPx),
            geo);
    }

    /// <summary>
    /// 平移主体矩形 <c>_body</c> 的 X/Y 与尾巴尖 <c>_tailTip</c>，返回新实例。
    /// 两者必须一起动：只移主体会让尾巴尖留在原地，尾巴被拉长/改向。描边色与填充色保留。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new BubbleAnnotation(
            new Rect(_body.X + dx, _body.Y + dy, _body.Width, _body.Height),
            new Point(_tailTip.X + dx, _tailTip.Y + dy),
            _stroke, _fill);
}

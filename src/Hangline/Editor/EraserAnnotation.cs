namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 擦除标注的公共基类（v0.4.1 Task 6）。
///
/// 语义（最容易搞错的地方）：擦除**不是画白色**，而是「让这块区域里的其它标注消失，
/// 露出底下原图」。真正的剔除由 <see cref="EraseMask.Filter"/> 在
/// <see cref="AnnotationRenderer.Bake"/> 里做——本类<b>不往像素里涂任何东西</b>，
/// <see cref="Draw"/> 是空实现。
///
/// 预览时只画一圈**虚线淡框**，提示「这块会被擦」，这样用户能看见自己的橡皮压在哪，
/// 而不会误以为已经擦掉了（真擦要等确认烘焙）。
///
/// <see cref="Annotation.Bounds"/> 必须正好等于擦除区域的外接矩形：
/// <see cref="EraseMask.Filter"/> 用中心点判定，擦除标注自己的中心点要落在自己区域内
/// 才会被自己剔掉（这正是「擦除自身不画」的实现方式）。
/// </summary>
public abstract class EraserAnnotation : Annotation
{
    /// <summary>
    /// 虚拟擦除的提示色（半透明淡青，和真实标注的红/黄明显区分）。
    /// 预览（<see cref="EditorOverlay"/> 拖动中）与已提交的擦除框共用同一个值，
    /// 两边看起来才一致——用户不会觉得"松手后颜色变了"。
    /// </summary>
    /// <summary>
    /// 擦除区的提示色（v0.5.1 调整）。
    ///
    /// v0.5.0 用的是半透明浅蓝 <c>#AA8CC8FF</c>，用户实测反馈「像在涂蓝色的荧光笔」——
    /// 蓝色在深色截图上非常抢眼，看着像新增的标注而不是擦除。
    ///
    /// 改成**近白的极淡灰** <c>#38FFFFFF</c>（22% 白）：视觉上是"这块被掏空了"，
    /// 而不是"这块被涂了颜色"。真正的擦除效果（露出原图）在烘焙阶段由
    /// <see cref="EraseMask"/> 实现，这里只是给一个不抢眼的边界提示。
    /// </summary>
    internal static readonly Color HintColor = Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF);

    /// <summary>
    /// 擦除区的提示描边色：比填充稍亮一点，保证白底截图上也看得到边界。
    /// </summary>
    internal static readonly Color HintBorderColor = Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF);

    /// <summary>本标注对应的擦除区域，供 <see cref="AnnotationRenderer.Bake"/> 收集。</summary>
    public abstract EraseRegion ToRegion();

    /// <summary>
    /// ⚠ 基类**刻意不提供**通用的 <see cref="Annotation.Translate"/>：
    /// 擦除的几何只有两种形态（矩形框 / 涂抹轨迹），没有共同的字段可平移，
    /// 而基类又无法凭空构造"正确的子类实例"（那会丢掉子类自己的几何）。
    /// 所以平移各自在 <see cref="RectEraserAnnotation"/> / <see cref="PenEraserAnnotation"/> 实现。
    /// </summary>
    public override abstract Annotation Translate(double dx, double dy);

    /// <summary>虚线样式：预览与烘焙共用，保证两个阶段看起来一样。</summary>
    protected static DoubleCollection DashPattern() => new() { 5, 4 };

    /// <summary>
    /// 烘焙阶段不画任何东西——这是「擦除 = 剔除其它标注」而非「涂白」的关键。
    /// 显式留空比不重写更清楚：读到这里的人会知道这是有意为之。
    /// </summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // 空实现：见 EraseMask.Filter / AnnotationRenderer.Bake。
    }

    /// <summary>
    /// 画擦除区提示（<paramref name="rect"/> 已是画布坐标）。
    ///
    /// v0.5.1 起：**淡白填充 + 更淡的虚线边**，不再是蓝色描边。
    /// 蓝色在深色截图上像"新涂的颜色"，误导用户；近白淡填充读作"这块被掏空了"，
    /// 与「擦除 = 露出原图」的语义一致。
    /// </summary>
    protected static void DrawHintRect(Canvas layer, Rect rect)
    {
        // 退化框（0 宽 / NaN）画出来会是 NaN 矩形，WPF 会抛。
        if (!(rect.Width > 0) || !(rect.Height > 0)) return;

        var r = new Rectangle
        {
            Width = rect.Width,
            Height = rect.Height,
            Fill = new SolidColorBrush(HintColor),
            Stroke = new SolidColorBrush(HintBorderColor),
            StrokeThickness = 1.0,
            StrokeDashArray = DashPattern(),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(r, rect.X);
        Canvas.SetTop(r, rect.Y);
        layer.Children.Add(r);
    }
}

/// <summary>
/// 矩形擦除（v0.4.1 Task 6）：拖一个框，**框内**的其它标注失效。
///
/// 判定用其它标注的 Bounds 中心点是否落在本框内——所以「只是边角被压到」的大箭头
/// 不会被误擦，符合「我明明只擦那一小块」的直觉。
/// </summary>
public sealed class RectEraserAnnotation : EraserAnnotation
{
    private readonly Rect _rect;

    public RectEraserAnnotation(Rect rect)
    {
        // 负尺寸收成 0：Bounds 若是负数，中心点会算出框外的位置，
        // 于是擦除标注自己不会被自己剔掉，反而会画出虚线框——语义就错了。
        _rect = new Rect(
            Math.Min(rect.X, rect.X + rect.Width),
            Math.Min(rect.Y, rect.Y + rect.Height),
            Math.Abs(rect.Width),
            Math.Abs(rect.Height));
    }

    public override Rect Bounds => _rect;

    /// <summary>擦除框（供验证读取）。</summary>
    public Rect EraseRect => _rect;

    public override EraseRegion ToRegion() =>
        EraseRegion.ForRect(_rect.X, _rect.Y, _rect.Width, _rect.Height);

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局时 s 可能是 NaN / 0 / 负数：乘下去矩形会变 NaN，WPF 布局会抛。
        // !(s > 0) 而不是 s <= 0——NaN 参与比较恒为 false，只有取反才拦得住。
        if (!(s > 0)) return;

        DrawHintRect(layer, new Rect(
            ox + _rect.X * s, oy + _rect.Y * s,
            _rect.Width * s, _rect.Height * s));
    }

    /// <summary>平移擦除框 <c>_rect</c> 的 X/Y（宽高不变），返回新实例。</summary>
    public override Annotation Translate(double dx, double dy) =>
        new RectEraserAnnotation(
            new Rect(_rect.X + dx, _rect.Y + dy, _rect.Width, _rect.Height));
}

/// <summary>
/// 画笔擦除（v0.4.1 Task 6）：涂抹轨迹上的其它标注失效。
///
/// 覆盖范围按**轨迹线段 + 笔刷半径**判定（见 <see cref="EraseMask.Contains"/>），
/// 而不是只按离散的采样点，否则快速划过的中间一段会漏擦。
/// </summary>
public sealed class PenEraserAnnotation : EraserAnnotation
{
    private readonly IReadOnlyList<Vec2> _path;
    private readonly double _radius;

    /// <summary>画笔擦除的最小半径：太小等于什么都没擦，用户会以为工具坏了。</summary>
    private const double MinRadius = 4;

    public PenEraserAnnotation(IReadOnlyList<Vec2> path, double radius)
    {
        _path = path ?? Array.Empty<Vec2>();
        _radius = double.IsNaN(radius) ? MinRadius : Math.Max(MinRadius, radius);
    }

    public override Rect Bounds
    {
        get
        {
            if (_path.Count == 0) return Rect.Empty;

            // 轨迹外扩半径后的包围盒：Bounds 必须比覆盖区域大，
            // 这样中心点才一定落在自己的覆盖范围内（「擦除自身不画」的前提）。
            var minX = _path.Min(p => p.X) - _radius;
            var minY = _path.Min(p => p.Y) - _radius;
            var maxX = _path.Max(p => p.X) + _radius;
            var maxY = _path.Max(p => p.Y) + _radius;
            return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        }
    }

    public override EraseRegion ToRegion() => EraseRegion.ForPath(_path, _radius);

    /// <summary>轨迹与半径（供验证读取）。</summary>
    public IReadOnlyList<Vec2> Path => _path;
    public double Radius => _radius;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        if (!(s > 0)) return;
        if (_path.Count < 2) return;   // 单点没有轨迹可画，烘焙时自然也不覆盖任何标注

        // v0.5.1：改成「淡白窄线 + 半透明宽底」两层。
        //
        // 原实现是一条与笔刷等宽的虚线（线宽 = 2*radius），在深色截图上像一条白色粗带，
        // 用户看着像"涂了颜色"。现在：
        //   1) 先铺一层与笔刷等宽的极淡白底（表示"这条带里会被擦掉"）
        //   2) 再叠一条 1.5px 的细虚线（表示轨迹中心）
        // 视觉上更接近"橡皮扫过留下的痕迹"，与矩形擦除的提示风格一致。
        var band = new Polyline
        {
            Stroke = new SolidColorBrush(HintColor),
            StrokeThickness = Math.Max(2, 2 * _radius * s),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in _path) band.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        layer.Children.Add(band);

        var center = new Polyline
        {
            Stroke = new SolidColorBrush(HintBorderColor),
            StrokeThickness = 1.5,
            StrokeDashArray = DashPattern(),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in _path) center.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        layer.Children.Add(center);
    }

    /// <summary>
    /// 平移轨迹 <c>_path</c> 的每个点（笔刷半径不变），返回新实例。
    /// 半径再进一次下界夹取是幂等的，走公开构造函数保持单一入口。
    /// </summary>
    public override Annotation Translate(double dx, double dy)
    {
        var moved = new Vec2[_path.Count];
        for (var i = 0; i < _path.Count; i++)
        {
            moved[i] = new Vec2(_path[i].X + dx, _path[i].Y + dy);
        }
        return new PenEraserAnnotation(moved, _radius);
    }
}

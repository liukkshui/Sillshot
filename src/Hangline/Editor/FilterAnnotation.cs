namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 滤镜标注的公共基类（v0.4.1 Task 7）。
///
/// 语义与马赛克一致：**像素处理在烘焙阶段由 <see cref="AnnotationRenderer"/> 做**
/// （它才拿得到原图），本类只负责「预览时让用户看见哪里会被处理」。
/// <see cref="Draw"/> 是空实现，与 <see cref="MosaicAnnotation"/> 同理。
///
/// 预览色用半透明的**淡紫**（0x99 0x9B 0x8C 0xC4）：与马赛克的灰、擦除的青区分开，
/// 用户一眼能看出「这是滤镜」而不是「已经马赛克了」——真滤镜要等确认烘焙。
/// </summary>
public abstract class FilterAnnotation : Annotation
{
    /// <summary>预览提示色（半透明淡紫）。</summary>
    internal static readonly Color HintColor = Color.FromArgb(0x99, 0xC4, 0x9B, 0x8C);

    /// <summary>本标注选择的滤镜种类。</summary>
    public FilterKind Kind { get; }

    /// <summary>
    /// 滤镜强度（0..1）。**v0.5.0 对齐 Snow Shot**：源码默认 0.5。
    /// </summary>
    public double Strength { get; }

    /// <summary>
    /// ⚠ 基类**刻意不提供**通用的 <see cref="Annotation.Translate"/>：
    /// 作用区域有两种形态（矩形框 / 涂抹轨迹），没有共同的几何字段可平移，
    /// 而基类无法凭空构造正确的子类实例。平移各自在
    /// <see cref="RectFilterAnnotation"/> / <see cref="PenFilterAnnotation"/> 实现。
    /// </summary>
    public override abstract Annotation Translate(double dx, double dy);

    protected FilterAnnotation(FilterKind kind, double strength)
    {
        Kind = kind;
        // NaN 当 0（无操作）；上限夹到 1。下限不夹到 0 以上——0 本来就该是无操作。
        Strength = double.IsNaN(strength) ? 0.0 : Math.Clamp(strength, 0.0, 1.0);
    }

    /// <summary>
    /// 烘焙阶段不画任何东西——像素滤镜由 <see cref="AnnotationRenderer.Bake"/> 统一施加。
    /// 显式留空比不重写更清楚。
    /// </summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // 空实现：见 AnnotationRenderer.Bake 的像素阶段。
    }

    /// <summary>贴一块半透明提示矩形（<paramref name="rect"/> 已是画布坐标）。</summary>
    internal static void DrawHintRect(Canvas layer, Rect rect, double scale)
    {
        // 退化框（0 宽 / NaN / 非正缩放）画出来会是 NaN 矩形，WPF 布局会抛。
        if (!(scale > 0) || !(rect.Width > 0) || !(rect.Height > 0)) return;

        var r = new Rectangle
        {
            Width = rect.Width,
            Height = rect.Height,
            Fill = new SolidColorBrush(HintColor),
            Stroke = new SolidColorBrush(Color.FromArgb(0xCC, 0x8C, 0xC4, 0x9B)),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(r, rect.X);
        Canvas.SetTop(r, rect.Y);
        layer.Children.Add(r);
    }
}

/// <summary>
/// 矩形滤镜（v0.4.1 Task 7）：拖一个矩形，**整块**施加所选滤镜。
///
/// 与 <see cref="RectEraserAnnotation"/> 的区别：擦除让标注消失，滤镜**改像素**。
/// 所以它必须参与 <see cref="EraseMask.Filter"/> 的剔除（Bounds 会被擦除框压到）。
/// </summary>
public sealed class RectFilterAnnotation : FilterAnnotation
{
    private readonly Rect _rect;

    public RectFilterAnnotation(Rect rect, FilterKind kind, double strength)
        : base(kind, strength)
    {
        // 负尺寸收成正的：否则 Bounds 中心点会落在框外，被擦除时判定就错了。
        _rect = new Rect(
            Math.Min(rect.X, rect.X + rect.Width),
            Math.Min(rect.Y, rect.Y + rect.Height),
            Math.Abs(rect.Width),
            Math.Abs(rect.Height));
    }

    public override Rect Bounds => _rect;

    /// <summary>滤镜作用矩形（原图像素坐标，供 Renderer 读取）。</summary>
    public Rect Rect => _rect;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        DrawHintRect(layer, new Rect(
            ox + _rect.X * s, oy + _rect.Y * s,
            _rect.Width * s, _rect.Height * s), s);
    }

    /// <summary>
    /// 平移作用矩形 <c>_rect</c> 的 X/Y（宽高不变），返回新实例。
    /// 滤镜种类与强度保留（强度再进一次 Clamp 是幂等的）。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new RectFilterAnnotation(
            new Rect(_rect.X + dx, _rect.Y + dy, _rect.Width, _rect.Height),
            Kind, Strength);
}

/// <summary>
/// 画笔滤镜（v0.4.1 Task 7）：在涂抹轨迹上施加所选滤镜。
///
/// 覆盖范围沿用 <see cref="MosaicBrush.ComputeTiles"/> 算出的块：块就是逐个施加滤镜的
/// 作用区域，与涂抹式马赛克的覆盖范围完全一致（用户已经熟悉那个范围）。
///
/// ⚠ 已知取舍：画笔模式下的 <see cref="FilterKind.GaussianBlur"/> 退化为
/// <see cref="FilterKind.Mosaic"/>（见 <see cref="ImageFilters.BrushKind"/>）——
/// 逐块模糊会重复算边界、且块间有接缝。
/// </summary>
public sealed class PenFilterAnnotation : FilterAnnotation
{
    private readonly IReadOnlyList<Vec2> _path;
    private readonly double _radius;

    /// <summary>块大小：与涂抹式马赛克一致（9 像素），预览与烘焙才完全重合。</summary>
    public const int DefaultBlockSize = 9;

    public PenFilterAnnotation(
        IReadOnlyList<Vec2> path, double radius, FilterKind kind, double strength)
        : base(kind, strength)
    {
        _path = path ?? Array.Empty<Vec2>();
        _radius = double.IsNaN(radius) ? 0.0 : Math.Max(0.0, radius);
    }

    public override Rect Bounds
    {
        get
        {
            var b = MosaicBrush.ComputeTiles(_path, _radius, DefaultBlockSize).Bounds;
            return new Rect(b.X, b.Y, Math.Max(1, b.Width), Math.Max(1, b.Height));
        }
    }

    /// <summary>涂抹轨迹（原图像素坐标）。</summary>
    public IReadOnlyList<Vec2> Path => _path;

    /// <summary>笔刷半径（像素）。</summary>
    public double Radius => _radius;

    /// <summary>块大小（像素）。</summary>
    public int BlockSize => DefaultBlockSize;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        if (!(s > 0)) return;

        var brush = MosaicBrush.ComputeTiles(_path, _radius, DefaultBlockSize);
        foreach (var t in brush.Tiles)
        {
            DrawHintRect(layer, new Rect(
                ox + t.X * s, oy + t.Y * s, t.Width * s, t.Height * s), s);
        }
    }

    /// <summary>
    /// 平移轨迹 <c>_path</c> 的每个点（笔刷半径不变），返回新实例。
    /// 滤镜种类与强度保留。
    /// </summary>
    public override Annotation Translate(double dx, double dy)
    {
        var moved = new Vec2[_path.Count];
        for (var i = 0; i < _path.Count; i++)
        {
            moved[i] = new Vec2(_path[i].X + dx, _path[i].Y + dy);
        }
        return new PenFilterAnnotation(moved, _radius, Kind, Strength);
    }
}

namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 擦除标注的公共基类（v0.4.1 Task 6，v0.5.1 重做预览）。
///
/// 语义（最容易搞错的地方）：擦除**不是画白色**，而是「让这块区域里的其它标注消失，
/// 露出底下原图」。真正的剔除由 <see cref="EraseMask.Filter"/> 在
/// <see cref="AnnotationRenderer.Bake"/> 里做——本类<b>不往像素里涂任何东西</b>，
/// <see cref="Draw"/> 是空实现。
///
/// <b>v0.5.1 预览的改法（用户反馈驱动）</b>：v0.5.0 的预览只画一圈半透明**浅蓝**虚线框，
/// 用户原话是「用起来像是涂蓝色的荧光笔一样」——蓝色在截图上太抢眼，读起来像"新增颜色"，
/// 完全不像"擦掉"。现在预览直接**把原图那块铺回画布上**（矩形裁剪 / 沿轨迹裁剪），
/// 于是压在下面的标注被盖住、露出原图像素，与烘焙后真正的擦除结果视觉一致；
/// 边界只留一条极淡的白虚线（<c>#40FFFFFF</c>）提示"这块是擦除区"，不再用蓝色。
///
/// <see cref="Annotation.Bounds"/> 必须正好等于擦除区域的外接矩形：
/// <see cref="EraseMask.Filter"/> 用中心点判定，擦除标注自己的中心点要落在自己区域内
/// 才会被自己剔掉（这正是「擦除自身不画」的实现方式）。
/// </summary>
public abstract class EraserAnnotation : Annotation
{
    /// <summary>
    /// 擦除区的边界提示色：<b>极淡的灰白</b>（25% 白）。
    ///
    /// v0.5.0 用的是半透明浅蓝 <c>#AA8CC8FF</c>，在深色截图上像一支蓝色荧光笔。
    /// 这里刻意压到接近看不见：擦除的主体内容必须是**原图像素**，
    /// 边框只负责让用户在纯色背景上也找得到自己的橡皮压在哪。
    /// </summary>
    internal static readonly Color HintColor = Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);

    /// <summary>
    /// 擦除区边界虚线。与 <see cref="HintColor"/> 同值：v0.5.1 起填充不再是"色块"，
    /// 两者分开只是为了让调用点读起来明确（将来想微调填充也不必改描边）。
    /// </summary>
    internal static readonly Color HintBorderColor = Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF);

    /// <summary>
    /// 源图快照（v0.5.1）：预览要"露出原图"，就必须真的能取到原图像素。
    ///
    /// 为 null 时（旧调用点、或源图转换失败）退回「只有一条淡虚线边界」——
    /// 至少不再是蓝色，也不会假装自己擦掉了什么。
    /// </summary>
    private readonly SourceFrame? _source;

    /// <summary>本标注对应的擦除区域，供 <see cref="AnnotationRenderer.Bake"/> 收集。</summary>
    public abstract EraseRegion ToRegion();

    /// <param name="source">源图快照；null = 只能画边界提示。</param>
    protected EraserAnnotation(SourceFrame? source)
    {
        _source = source;
    }

    /// <summary>源图快照（供验证读取）。</summary>
    public SourceFrame? Source => _source;

    /// <summary>
    /// ⚠ 基类**刻意不提供**通用的 <see cref="Annotation.Translate"/>：
    /// 擦除的几何只有两种形态（矩形框 / 涂抹轨迹），没有共同的字段可平移，
    /// 而基类又无法凭空构造"正确的子类实例"（那会丢掉子类自己的几何）。
    /// 所以平移各自在 <see cref="RectEraserAnnotation"/> / <see cref="PenEraserAnnotation"/> 实现。
    /// </summary>
    public override abstract Annotation Translate(double dx, double dy);

    /// <summary>虚线样式：矩形与画笔共用，两个阶段看起来才一致。</summary>
    protected static DoubleCollection DashPattern() => new() { 5, 4 };

    /// <summary>
    /// 只画**边界提示**，不铺原图（v0.5.1）。
    ///
    /// 用途：已提交的擦除标注在编辑器里只需要一条"这里擦过"的淡虚线。
    /// 真正的"露出原图"由 <see cref="EditorOverlay"/> 的剔除逻辑实现
    /// （不画被剔除的标注，画布底层的原图自然露出来），
    /// 所以这里绝不能再填色或贴图——那会把刚露出来的原图重新盖住。
    /// </summary>
    public abstract void RenderHint(Canvas layer, double ox, double oy, double s);

    /// <summary>
    /// 烘焙阶段不画任何东西——这是「擦除 = 剔除其它标注」而非「涂白」的关键。
    /// 显式留空比不重写更清楚：读到这里的人会知道这是有意为之。
    /// </summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // 空实现：见 EraseMask.Filter / AnnotationRenderer.Bake。
    }

    /// <summary>
    /// 只画一条极淡的虚线边（**不填色**）。已提交的擦除区用它标位置。
    ///
    /// 为什么这里绝不能有 Fill：已提交状态下"露出原图"是靠"不画被剔除的标注"实现的，
    /// 一旦填色，刚露出来的原图就被重新盖住了——又变回 v0.5.0 那个"涂了一层东西"的观感。
    /// </summary>
    internal static void DrawHintBorderOnly(Canvas layer, Rect rect)
    {
        if (!(rect.Width > 0) || !(rect.Height > 0)) return;

        var r = new Rectangle
        {
            Width = rect.Width,
            Height = rect.Height,
            // Fill 显式不设（null）：见上面的说明。
            Stroke = new SolidColorBrush(HintBorderColor),
            StrokeThickness = 1,
            StrokeDashArray = DashPattern(),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(r, rect.X);
        Canvas.SetTop(r, rect.Y);
        layer.Children.Add(r);
    }

    /// <summary>
    /// 画「矩形擦除区」的预览：**先把原图那块铺上去，再叠一条极淡虚线边**。
    ///
    /// 参数全是**画布坐标**：<paramref name="canvasRect"/> 是这块在画布上的显示矩形，
    /// <paramref name="sourceRect"/> 是对应的**原图像素**矩形（可能被图边界裁过）。
    ///
    /// 为什么不用半透明色块：用户要看到的是「这里露出了原图」，色块无论什么颜色
    /// 都读成"涂了一层东西"。铺原图像素是唯一与烘焙语义对齐的画法。
    /// </summary>
    /// <param name="layer">预览画布。</param>
    /// <param name="canvasRect">擦除区在画布上的矩形（未裁剪到图边界的原始请求）。</param>
    /// <param name="pxPerDip">原图像素 / 画布 DIP 的缩放比（= 1/scale）。</param>
    internal static void DrawRevealRect(
        Canvas layer, Rect canvasRect, double pxPerDip, SourceFrame? source)
    {
        // 退化框（0 宽 / NaN）画出来会是 NaN 矩形，WPF 布局会抛。
        if (!(canvasRect.Width > 0) || !(canvasRect.Height > 0)) return;
        if (!(pxPerDip > 0)) return;   // NaN / 0 缩放：整个坐标系不可信，什么都不画

        // ① 铺原图：这块露出它真正的像素。
        //
        //    裁剪用**原图像素**坐标算，再用裁剪后**实际**落点（PixelCrop.X/Y）反推画布位置：
        //    擦除框拖到图外（黑边上）时，请求矩形会被夹，落点会平移。
        //    若仍按原始 canvasRect 定位，那块原图会被拉伸着铺到错的位置上。
        if (source is not null)
        {
            var reqX = (int)Math.Floor(canvasRect.X * pxPerDip);
            var reqY = (int)Math.Floor(canvasRect.Y * pxPerDip);
            var reqW = (int)Math.Ceiling(canvasRect.Width * pxPerDip);
            var reqH = (int)Math.Ceiling(canvasRect.Height * pxPerDip);

            var crop = MosaicSampler.Crop(source.Pixels, source.Width, source.Height,
                reqX, reqY, Math.Max(1, reqW), Math.Max(1, reqH));

            if (!crop.IsEmpty)
            {
                try
                {
                    var bmp = BitmapSource.Create(
                        crop.Width, crop.Height, 96, 96,
                        PixelFormats.Bgra32, null, crop.Pixels, crop.Width * 4);
                    bmp.Freeze();

                    var img = new Image
                    {
                        Source = bmp,
                        // Fill：裁剪块正好是这块的像素，拉伸到 canvasRect 才是像素级 1:1。
                        Stretch = Stretch.Fill,
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(img, crop.X / pxPerDip);
                    Canvas.SetTop(img, crop.Y / pxPerDip);
                    img.Width = crop.Width / pxPerDip;
                    img.Height = crop.Height / pxPerDip;
                    layer.Children.Add(img);
                }
                catch (Exception ex)
                {
                    // 单块裁剪失败不该让预览炸掉（用户会连笔都画不了）。
                    Hangline.Diagnostics.Log.Debug(
                        $"擦除预览裁剪失败（{crop.X},{crop.Y},{crop.Width},{crop.Height}）：{ex.GetType().Name}");
                }
            }
        }

        // ② 极淡虚线边界：告诉用户"这块是擦除区"，但绝不抢原图的视线。
        var border = new Rectangle
        {
            Width = canvasRect.Width,
            Height = canvasRect.Height,
            Stroke = new SolidColorBrush(HintBorderColor),
            StrokeThickness = 1,
            StrokeDashArray = DashPattern(),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(border, canvasRect.X);
        Canvas.SetTop(border, canvasRect.Y);
        layer.Children.Add(border);
    }

    /// <summary>
    /// 画「画笔擦除」的预览：沿轨迹把**原图**裁成一条圆头带，铺在画布上。
    ///
    /// 实现选型：<c>Image</c> + 轨迹加宽后的几何做 <see cref="UIElement.Clip"/>。
    /// 为什么不逐段贴小图：一条轨迹有几十上百段，逐段建元素会让拖动重绘明显变卡；
    /// 而几何裁剪一次就得到整条带（圆角接合 + 圆头端帽），
    /// 与烘焙时「点到轨迹线段距离 ≤ 半径」的胶囊判定在形状上一致。
    ///
    /// 坐标系：<c>Image</c> 放在 (ox, oy)，于是它的**局部**坐标就是
    /// <c>原图像素 × scale</c>（不需要再减原点）。裁剪几何必须建在这个局部坐标系里。
    /// </summary>
    internal static void DrawRevealBand(
        Canvas layer, IReadOnlyList<Vec2> path, double radiusPx,
        double ox, double oy, double s, SourceFrame? source)
    {
        if (!(s > 0) || path is null || path.Count < 2) return;

        var width = source is not null ? 2 * Math.Max(1, radiusPx) * s : Math.Max(1.5, radiusPx * s);

        // ① 原图带：把整张原图放上去，用加宽后的轨迹几何裁掉其余部分。
        if (source?.Bitmap is not null)
        {
            var imgW = source.Width * s;
            var imgH = source.Height * s;

            var clip = BuildBandGeometry(path, width, s);
            if (clip is not null)
            {
                try
                {
                    var img = new Image
                    {
                        Source = source.Bitmap,
                        Stretch = Stretch.Fill,
                        Width = imgW,
                        Height = imgH,
                        Clip = clip,
                        IsHitTestVisible = false,
                    };
                    Canvas.SetLeft(img, ox);
                    Canvas.SetTop(img, oy);
                    layer.Children.Add(img);
                }
                catch (Exception ex)
                {
                    // 几何裁剪在极端缩放/退化轨迹下可能抛（负数宽度等）。
                    // 退回下面的细虚线，至少轨迹还能看见。
                    Hangline.Diagnostics.Log.Debug(
                        $"擦除预览轨迹裁剪失败：{ex.GetType().Name}");
                }
            }
        }

        // ② 极淡的中心细虚线：只标出橡皮走过的路径，不做"宽色带"（那正是荧光笔的观感）。
        var center = new Polyline
        {
            Stroke = new SolidColorBrush(HintColor),
            StrokeThickness = 1,
            StrokeDashArray = DashPattern(),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in path)
        {
            center.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        }
        layer.Children.Add(center);
    }

    /// <summary>
    /// 把轨迹加宽成一条带（圆角接合、圆头端帽），坐标是**画布局部空间**（<c>像素 × s</c>）。
    ///
    /// 加宽失败（退化轨迹 / 非有限坐标）返回 null，调用方退回只画中心线。
    /// </summary>
    private static Geometry? BuildBandGeometry(IReadOnlyList<Vec2> path, double widthDip, double s)
    {
        if (!(widthDip > 0) || !(s > 0)) return null;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var started = false;
            foreach (var p in path)
            {
                // 非有限坐标（NaN/∞）直接跳过：塞进几何会让 GetWidenedPathGeometry 抛。
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;

                var x = p.X * s;
                var y = p.Y * s;
                if (!started)
                {
                    ctx.BeginFigure(new Point(x, y), false, false);
                    started = true;
                }
                else
                {
                    ctx.LineTo(new Point(x, y), true, false);
                }
            }

            if (!started) return null;
        }
        geo.Freeze();

        var pen = new Pen(Brushes.Black, widthDip)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };

        try
        {
            var widened = geo.GetWidenedPathGeometry(pen);
            widened.Freeze();
            return widened;
        }
        catch (Exception ex)
        {
            Hangline.Diagnostics.Log.Debug($"轨迹加宽失败：{ex.GetType().Name}");
            return null;
        }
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
        : this(rect, null)
    {
    }

    /// <param name="rect">擦除框（原图像素）。</param>
    /// <param name="source">源图快照；传了才能"露出原图"。</param>
    public RectEraserAnnotation(Rect rect, SourceFrame? source)
        : base(source)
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

    /// <summary>
    /// 拖动中的预览：**铺原图那块 + 淡虚线边**（v0.5.1）。
    ///
    /// 与 <see cref="RenderHint"/> 不同，拖动中的画布上还压着旧标注，
    /// 直接铺原图才能让用户立刻看出"这块会被掸干净"。
    /// </summary>
    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局时 s 可能是 NaN / 0 / 负数：乘下去矩形会变 NaN，WPF 布局会抛。
        // !(s > 0) 而不是 s <= 0——NaN 参与比较恒为 false，只有取反才拦得住。
        if (!(s > 0)) return;

        DrawRevealRect(
            layer,
            new Rect(ox + _rect.X * s, oy + _rect.Y * s, _rect.Width * s, _rect.Height * s),
            // pxPerDip = 原图像素 / 画布 DIP。s 是 "DIP / 像素"，取倒数即得。
            1.0 / s,
            Source);
    }

    /// <summary>只画淡虚线边（已提交状态下用，见 <see cref="RenderHint"/> 的说明）。</summary>
    public override void RenderHint(Canvas layer, double ox, double oy, double s)
    {
        if (!(s > 0)) return;

        DrawHintBorderOnly(layer, new Rect(
            ox + _rect.X * s, oy + _rect.Y * s, _rect.Width * s, _rect.Height * s));
    }

    /// <summary>
    /// 平移擦除框 <c>_rect</c> 的 X/Y（宽高不变），返回新实例。
    /// 源图必须带过去：否则拖动一下预览就从"露出原图"退回"只有一条淡边"。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new RectEraserAnnotation(
            new Rect(_rect.X + dx, _rect.Y + dy, _rect.Width, _rect.Height),
            Source);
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
        : this(path, radius, null)
    {
    }

    /// <param name="path">涂抹轨迹（原图像素）。</param>
    /// <param name="radius">笔刷半径（原图像素）。</param>
    /// <param name="source">源图快照；传了才能"露出原图"。</param>
    public PenEraserAnnotation(IReadOnlyList<Vec2> path, double radius, SourceFrame? source)
        : base(source)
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

        DrawRevealBand(layer, _path, _radius, ox, oy, s, Source);
    }

    /// <summary>只画中心淡虚线（已提交状态下用，见 <see cref="RenderHint"/> 的说明）。</summary>
    public override void RenderHint(Canvas layer, double ox, double oy, double s)
    {
        if (!(s > 0)) return;
        if (_path.Count < 2) return;

        var center = new Polyline
        {
            Stroke = new SolidColorBrush(HintColor),
            StrokeThickness = 1,
            StrokeDashArray = DashPattern(),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in _path) center.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        layer.Children.Add(center);
    }

    /// <summary>
    /// 平移轨迹 <c>_path</c> 的每个点（笔刷半径与源图不变），返回新实例。
    /// 半径再进一次下界夹取是幂等的，走公开构造函数保持单一入口。
    /// </summary>
    public override Annotation Translate(double dx, double dy)
    {
        var moved = new Vec2[_path.Count];
        for (var i = 0; i < _path.Count; i++)
        {
            moved[i] = new Vec2(_path[i].X + dx, _path[i].Y + dy);
        }
        return new PenEraserAnnotation(moved, _radius, Source);
    }
}

namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hangline.Core;

/// <summary>
/// 平铺水印（v0.4.1 Task 10）：斜向重复的文字，铺满整张图。
///
/// 落点全部来自 Core 的 <see cref="WatermarkGeometry.Tiles"/>（纯逻辑、可单测、
/// 带 400 个落点的上限）。本文件只负责画。
///
/// **两阶段分工**：
/// - 预览（<see cref="Render"/>）：每个落点一个 <see cref="TextBlock"/>，
///   `RenderTransform = RotateTransform` + `RenderTransformOrigin = (.5,.5)` 旋转。
/// - 烘焙（<see cref="Draw"/>）：<see cref="FormattedText"/> + `PushTransform` 旋转。
///   这里**不能**用 `RenderTransform`——<see cref="DrawingContext"/> 上没有那个东西，
///   矢量阶段的旋转只能靠推入变换。
///
/// **预览不按缩放改字号**是对的：<see cref="TextBlock.FontSize"/> 用
/// <c>fontSize × s</c>，与烘焙一致（烘焙时字号就是原图像素）。
///
/// ⚠ **不支持平移（v0.5.0 Select）**：水印的落点不是坐标数据，而是由
/// <see cref="WatermarkGeometry.Tiles"/> 按「整张图的宽高 + 步长 + 角度」**重新铺满**算出来的，
/// 且 <see cref="Draw"/> 用的外框就是 <c>imageBounds</c>（整图）。平移它等于平移"整张图"，
/// 没有任何可见效果，反而会让 <see cref="Bounds"/> 与落点脱节（<see cref="Bounds"/> 也不带位移概念）。
/// 所以本类**刻意不重写 <see cref="Annotation.Translate"/>**，沿用基类的"返回自身"默认实现，
/// 拖动时 Select 应当把它当成不可移动的标注（区别于"实现了但没动"）。
/// </summary>
public sealed class WatermarkAnnotation : Annotation
{
    /// <summary>水印文字的最小字号：再小烘焙出来只是一排灰点，看不清等于没盖。</summary>
    public const double MinFontSize = 8;

    private readonly string _text;
    private readonly Color _color;
    private readonly double _fontSize;
    private readonly double _opacity;
    private readonly double _stepX;
    private readonly double _stepY;
    private readonly double _angleDeg;
    private readonly int _imageWidth;
    private readonly int _imageHeight;

    /// <summary>落点上限（简报指定 400）。超出时 Core 会自动放大步长而不是舍弃落点。</summary>
    public const int MaxTiles = WatermarkGeometry.DefaultMaxTiles;

    /// <param name="opacity">不透明度，夹到 [0,1]；0 等于不画。</param>
    /// <param name="angleDeg">斜向角度（-45 常见）。</param>
    /// <param name="imageWidth">
    /// 原图像素宽。**预览需要它**（Ruling R1：预览阶段拿不到真实图尺寸，
    /// <c>layer.Width</c> 是画布的 DIP 宽度，未布局时还是 0/NaN）。
    /// 传 0 表示未知：预览按画布尺寸估算，烘焙永远用 <c>imageBounds</c>。
    /// </param>
    public WatermarkAnnotation(
        string text, Color color, double fontSize,
        double opacity, double stepX, double stepY, double angleDeg,
        int imageWidth = 0, int imageHeight = 0)
    {
        _imageWidth = imageWidth;
        _imageHeight = imageHeight;
        _text = text ?? string.Empty;
        _color = color;
        _fontSize = double.IsNaN(fontSize) ? MinFontSize : Math.Max(MinFontSize, fontSize);
        // NaN 当 0（不画），而不是当 1（全不透明）——宁可什么都不盖。
        _opacity = double.IsNaN(opacity) ? 0.0 : Math.Clamp(opacity, 0.0, 1.0);
        // 步长保持原样交给 Core：它自己会判非法（<=0 / NaN）并返回空。
        _stepX = stepX;
        _stepY = stepY;
        _angleDeg = double.IsFinite(angleDeg) ? angleDeg : 0.0;
    }

    /// <summary>水印文字（供验证读取）。</summary>
    public string Text => _text;

    /// <summary>字号（原图像素，已夹到 &gt;= <see cref="MinFontSize"/>）。</summary>
    public double FontSize => _fontSize;

    /// <summary>不透明度（已夹到 [0,1]）。</summary>
    public double Opacity => _opacity;

    /// <summary>横向间距（原图像素）。</summary>
    public double StepX => _stepX;

    /// <summary>纵向间距（原图像素）。</summary>
    public double StepY => _stepY;

    /// <summary>斜向角度（度）。</summary>
    public double AngleDeg => _angleDeg;

    /// <summary>当前图尺寸下的落点（供验证 / 渲染读取）。</summary>
    public IReadOnlyList<WatermarkTile> Tiles(int imageWidth, int imageHeight) =>
        WatermarkGeometry.Tiles(imageWidth, imageHeight, _stepX, _stepY, _angleDeg, MaxTiles);

    /// <summary>
    /// 覆盖范围 = 整张图（水印本来就铺满）。无参的 <see cref="Bounds"/> 拿不到图尺寸，
    /// 这里给一个**极大矩形**：它的作用是"别被 <c>PushIfMeaningful</c> 的
    /// 宽高 &lt; 3 判据丢掉"、"别被擦除框的中心点判定误伤到自己的中心"。
    ///
    /// ⚠ 真正要冷却的是：**水印永远不该被擦除剔除**——擦一个框就把全图水印擦掉
    /// 显然不是用户的意思。见 <see cref="AnnotationRenderer.Bake"/> 里的水印快路径。
    /// </summary>
    public override Rect Bounds =>
        new(0, 0, Math.Max(1, _stepX * 100), Math.Max(1, _stepY * 100));

    /// <summary>文字的实际不透明度色（带 alpha）。</summary>
    private Brush BrushWithOpacity()
    {
        var c = Color.FromArgb(
            (byte)Math.Round(_opacity * 255), _color.R, _color.G, _color.B);
        return new SolidColorBrush(c);
    }

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局时 s 可能是 NaN / 0 / 负数：字号会变 NaN，TextBlock 会抛。
        if (!(s > 0)) return;
        if (_text.Length == 0 || !(_opacity > 0)) return;

        // 落点网格要用**原图像素**口径：泼到画布上时每个落点再乘 s。
        // 图尺寸优先用构造时带进来的（Ruling R1：预览阶段读不到真实图尺寸——
        // layer.Width 是画布 DIP，未布局时还可能 0/NaN）。
        var w = _imageWidth;
        var h = _imageHeight;
        if (!(w > 0) || !(h > 0))
        {
            // 未知图尺寸时按画布反推（s <= 0 已在上面拦住，这里不会除零）。
            w = (int)Math.Max(1, Math.Round(layer.Width / s));
            h = (int)Math.Max(1, Math.Round(layer.Height / s));
        }

        var tiles = WatermarkGeometry.Tiles(w, h, _stepX, _stepY, _angleDeg, MaxTiles);
        var brush = BrushWithOpacity();

        foreach (var t in tiles)
        {
            var tb = new TextBlock
            {
                Text = _text,
                Foreground = brush,
                FontSize = Math.Max(8, _fontSize * s),
                FontWeight = FontWeights.Bold,
                FontFamily = new FontFamily("Microsoft YaHei"),
                IsHitTestVisible = false,
                // 旋转必须绕文字自身中心：绕左上角转会让整片水印系统性偏移出图。
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(_angleDeg),
            };
            Canvas.SetLeft(tb, ox + t.X * s);
            Canvas.SetTop(tb, oy + t.Y * s);
            layer.Children.Add(tb);
        }
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        if (_text.Length == 0 || !(_opacity > 0)) return;

        var tiles = Tiles((int)imageBounds.Width, (int)imageBounds.Height);
        if (tiles.Count == 0) return;

        var brush = BrushWithOpacity();
        var typeface = new Typeface(
            new FontFamily("Microsoft YaHei"), FontStyles.Normal,
            FontWeights.Bold, FontStretches.Normal);

        var ft = new FormattedText(
            _text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            typeface,
            _fontSize,
            brush,
            1.0);

        // 旋转轴 = 文字自身的中心（与预览的 RenderTransformOrigin = (.5,.5) 同一语义）。
        // 先把原点平移到落点，再绕「文字中心」转：转完之后文字仍然占着落点那块，
        // 不绕左上角转，整片水印才不会系统性偏出图。
        //
        // 每块新建一个 RotateTransform 而不是复用同一个实例：DrawingContext 的
        // PushTransform 会把变换交给下层渲染，复用同一未冻结的 Freezable 属于
        // 「同一实例被多处引用」，语义上没问题但容易在后续加动效时踩到共享状态。
        // 落点上限 400，这点分配代价可以忽略。
        var halfW = ft.WidthIncludingTrailingWhitespace / 2;
        var halfH = ft.Height / 2;

        foreach (var t in tiles)
        {
            dc.PushTransform(new TranslateTransform(t.X, t.Y));
            dc.PushTransform(new RotateTransform(_angleDeg, halfW, halfH));
            dc.DrawText(ft, new Point(0, 0));
            dc.Pop();   // rotate
            dc.Pop();   // translate
        }
    }
}

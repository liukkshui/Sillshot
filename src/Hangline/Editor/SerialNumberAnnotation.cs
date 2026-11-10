namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hangline.Core;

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
/// 编号由编辑器分配（扫栈内已有序号取 Max+1，见 Core 的 <see cref="SerialNumberSequence"/>）。
///
/// **预览与烘焙的一致性**：<see cref="Draw"/> 画在**原图像素**坐标系，是唯一真相；
/// <see cref="Render"/> 不另画一套，而是把同一份几何套上「平移 + 等比缩放」放到画布上。
/// 于是预览里的线宽/字号/文字基线，相对图片尺寸的比例与烘焙产物完全相同
/// （即使确认时整图还要再缩到 70%，那也是等比缩小，相对比例不变）。
/// </summary>
public sealed class SerialNumberAnnotation : Annotation
{
    /// <summary>
    /// 描边宽度（**原图像素**）。预览经缩放变换后自动等比缩放。
    /// **v0.5.0 对齐 Snow Shot**：<c>SnowCanvasSerialNumberStyle::strokeWidth</c> 默认 2.0。
    /// </summary>
    private const double StrokeWidthPx = 2;

    /// <summary>
    /// 字号（**原图像素**）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasSerialNumberStyle::fontSize</c> 默认 24.0。
    ///
    /// 旧实现用「直径 × 0.5」推导（直径 28 → 字号 14），与源码的绝对字号不是一回事：
    /// 源码的 fontSize 是独立样式参数，不随徽章尺寸缩放。所以这里改成绝对常量。
    /// </summary>
    public const double DefaultFontSize = 24;

    /// <summary>
    /// 默认徽章直径（**原图像素**）。由源码 fontSize 24 反推：
    /// 字号/直径 ≈ 0.6 时字形在圆内留出约 20% 的边距（旧比例 0.5 配 28 直径时边距更宽）。
    /// 直径本身源码未给（它是几何参数而非样式参数），这里取能让 24 号字不出框的最小值。
    /// </summary>
    public const double DefaultDiameter = 40;

    private readonly long _number;
    private readonly double _centerX;
    private readonly double _centerY;
    private readonly BadgeShape _shape;
    private readonly Color _color;
    private readonly double _diameter;
    private readonly double _fontSize;

    public SerialNumberAnnotation(
        long number, double centerX, double centerY,
        BadgeShape shape, Color color, double diameter = DefaultDiameter,
        double fontSize = DefaultFontSize)
    {
        _number = number;
        _centerX = centerX;
        _centerY = centerY;
        _shape = shape;
        _color = color;
        _diameter = Math.Max(12, diameter);
        // 字号独立于直径（源码口径）。下限 6：再小烘焙出来只是几个像素点。
        _fontSize = double.IsNaN(fontSize) ? DefaultFontSize : Math.Max(6, fontSize);
    }

    /// <summary>该徽章的序号（编辑器靠它扫栈取 Max+1）。</summary>
    public long Number => _number;

    /// <summary>徽章直径（原图像素，供验证读取）。</summary>
    public double Diameter => _diameter;

    /// <summary>字号（原图像素，供验证读取）。</summary>
    public double FontSize => _fontSize;

    public override Rect Bounds => new(
        _centerX - _diameter / 2, _centerY - _diameter / 2, _diameter, _diameter);

    /// <summary>徽章底色：实心用纯色，描边用 0x22 的淡填充。</summary>
    private Brush FillOf(bool solid) => solid
        ? BrushOf(_color)
        : new SolidColorBrush(Color.FromArgb(0x22, _color.R, _color.G, _color.B));

    /// <summary>
    /// 预览：**直接复用 <see cref="Draw"/> 的几何**，只套一层「平移 + 等比缩放」变换。
    ///
    /// 为什么这样做（I-3）：如果预览自己另画一套（各自的描边公式、各自的文字度量），
    /// 两边的魔数迟早会漂移——第一版就漂了（预览 `Math.Max(1, 2*scale)`、烘焙固定 2；
    /// 预览文字靠 `top + size*0.22` 猜偏移、烘焙靠 `FormattedText` 真实度量）。
    /// 改成"把原图像素坐标搬到画布、再整体缩放"之后，笔画粗细、字号、文字基线
    /// 全部由 <see cref="Draw"/> 这唯一真相决定，预览与烘焙**在数学上不可能不一致**。
    /// </summary>
    public override void Render(Canvas layer, double ox, double oy, double scale)
    {
        // 未布局（或截图异常）时 scale 可能是 NaN / 0 / 负数，算下去字号会收到 NaN 而抛。
        // 用 !(x > 0) 而不是 x <= 0：NaN 参与任何比较都是 false，只有取反才拦得住它。
        if (!(scale > 0)) return;

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(ox, oy));
            dc.PushTransform(new ScaleTransform(scale, scale));
            // 预览只画徽章本身，不知道也不需要原图边界（本类用不到 imageBounds），
            // 传 Rect.Empty 明确表示"没有图像范围信息"，不许凭空猜一个大小。
            Draw(dc, Rect.Empty);           // 同一份几何，同一套参数
            dc.Pop();                       // ScaleTransform
            dc.Pop();                       // TranslateTransform
        }

        layer.Children.Add(new VisualHost(visual) { IsHitTestVisible = false });
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var r = _diameter / 2;
        var rect = new Rect(_centerX - r, _centerY - r, _diameter, _diameter);
        var solid = _shape is BadgeShape.SolidCircle or BadgeShape.SolidSquare;

        var pen = new Pen(BrushOf(_color), StrokeWidthPx);
        var fill = FillOf(solid);

        if (_shape is BadgeShape.OutlinedCircle or BadgeShape.SolidCircle)
            dc.DrawEllipse(fill, pen, new Point(_centerX, _centerY), r, r);
        else
            dc.DrawRoundedRectangle(fill, pen, rect, _diameter * 0.15, _diameter * 0.15);

        var ft = FormatText(solid);

        dc.DrawText(ft, new Point(
            _centerX - ft.Width / 2,
            _centerY - ft.Height / 2));
    }

    /// <summary>
    /// 按**原图像素**字号构造序号文本。预览与烘焙共用，保证字形与基线一致。
    /// </summary>
    private FormattedText FormatText(bool solid) => new(
        SerialNumberFormat.ToText(_number, NumericStyle.Arabic),
        System.Globalization.CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight,
        new Typeface("Microsoft YaHei"),
        _fontSize,
        solid ? Brushes.White : BrushOf(_color),
        1.0);

    /// <summary>把一个已画好的 <see cref="DrawingVisual"/> 放进 Canvas 的轻量宿主。</summary>
    private sealed class VisualHost : FrameworkElement
    {
        private readonly Visual _child;

        public VisualHost(Visual child) => _child = child;

        protected override int VisualChildrenCount => 1;

        protected override Visual GetVisualChild(int index) => _child;
    }

    /// <summary>
    /// 平移徽章圆心 <c>_centerX</c> / <c>_centerY</c>，返回新实例。
    /// **序号 <c>_number</c> 保持不变**：移动一个已有编号的徽章不该重新编号。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new SerialNumberAnnotation(
            _number, _centerX + dx, _centerY + dy,
            _shape, _color, _diameter, _fontSize);
}

namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 放大镜（v0.4.1 Task 10）。
///
/// **语义**：镜片里显示的是「它自己那块区域放大后的样子」。
/// 目标矩形 = 镜片框，源矩形 = 目标按 <see cref="Factor"/> 缩小、与目标同心。
///
/// **两阶段分工（最容易翻车的地方）**：
/// - **烘焙**（<see cref="AnnotationRenderer.Bake"/>）：像素放大**必须**在位图组好之后、
///   矢量标注之前插入，见烘焙里的「2b)」段。若放到矢量阶段之后，抠到的会是已经画上
///   标注的图（镜片里带着别人的线）。
/// - **预览**（<see cref="Render"/>）：只画圆 + 边框 + 引线，**不放大**——预览阶段手里
///   只有原图在屏幕上的缩放显示，抠图会闪、会慢。
/// - <see cref="Draw"/> 负责矢量部分（边框 + 引线），像素由 Renderer 统一贴。
/// </summary>
public sealed class MagnifierAnnotation : Annotation
{
    /// <summary>
    /// 边框线宽（原图像素）。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasMagnifierStyle::strokeWidth</c> 默认 2.0（旧值 3 是错的）。
    /// </summary>
    private const double BorderWidthPx = 2;

    /// <summary>预览/烘焙都用的最小半径：小于它的镜片里几乎挤不下内容。</summary>
    public const double MinRadius = 12;

    /// <summary>
    /// 默认倍数。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasMagnifierStyle::factor</c> 默认 2.0（旧值 2.5 是错的）。
    ///
    /// 工具条暂不提供倍数调节（见报告"与简报不一致的地方"）。
    /// </summary>
    public const double DefaultFactor = 2.0;

    private readonly Point _center;
    private readonly double _radius;
    private readonly double _factor;
    private readonly Color _color;
    private readonly Point? _leaderTo;

    /// <summary>
    /// 默认描边色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasMagnifierStyle::stroke</c> 默认 <c>#F5222D</c>。
    /// </summary>
    public static readonly Color DefaultStrokeColor = Color.FromRgb(0xF5, 0x22, 0x2D);

    /// <summary>
    /// <paramref name="leaderTo"/>：引线指向的**原始位置**（图像像素）。
    /// 为 null 或落在镜片内时不画引线。
    /// <paramref name="color"/>：<c>null</c> 时用源码默认 <c>#F5222D</c>。
    /// </summary>
    public MagnifierAnnotation(
        Point center, double radius, double factor, Color? color = null, Point? leaderTo = null)
    {
        _center = center;
        // NaN 当最小值：NaN 一路乘下去会让 WPF 抛。!(_radius > 0) 才拦得住 NaN。
        _radius = double.IsNaN(radius) ? MinRadius : Math.Max(MinRadius, radius);
        _factor = factor;          // 夹取统一在 Core 的 FromCenter 里做，这里只存原值
        _color = color ?? DefaultStrokeColor;
        _leaderTo = leaderTo;
    }

    /// <summary>镜片圆心（供验证读取）。</summary>
    public Point Center => _center;

    /// <summary>镜片半径（供验证读取）。</summary>
    public double Radius => _radius;

    /// <summary>请求的倍数（未夹取；实际用 <see cref="MagnifierGeometry.FromCenter"/> 的夹取结果）。</summary>
    public double Factor => _factor;

    /// <summary>引线指向的原始位置（供验证读取）。</summary>
    public Point? LeaderTo => _leaderTo;

    /// <summary>
    /// 由真实图尺寸算出采样映射（Renderer / 探针用）。
    /// 退化时 <c>Factor == 0</c>，调用方必须跳过。
    /// </summary>
    public MagnifierMapping Mapping(double imageWidth, double imageHeight) =>
        MagnifierGeometry.FromCenter(
            _center.X, _center.Y, _radius, _factor,
            (int)imageWidth, (int)imageHeight);

    /// <summary>
    /// 覆盖范围：镜片外接方框，**并扩到引线终点**（否则烘焙的判定/擦除会漏掉引线，
    /// 而且引线可能伸得比镜片远很多）。
    ///
    /// 这里不依赖图尺寸（<see cref="Annotation.Bounds"/> 无参）：镜片圆最多被图裁掉一部分，
    /// 取未裁剪的方框是**上界**，对"太小就丢弃"和擦除判定都是安全的。
    /// </summary>
    public override Rect Bounds
    {
        get
        {
            var x0 = _center.X - _radius;
            var y0 = _center.Y - _radius;
            var x1 = _center.X + _radius;
            var y1 = _center.Y + _radius;

            if (_leaderTo is Point p)
            {
                x0 = Math.Min(x0, p.X);
                y0 = Math.Min(y0, p.Y);
                x1 = Math.Max(x1, p.X);
                y1 = Math.Max(y1, p.Y);
            }

            // 引线宽度不计（3px 线宽的视觉外扩不影响任何判据）。
            return new Rect(x0, y0, Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));
        }
    }

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局（或截图异常）时 s 可能是 NaN / 0 / 负数：算下去半径会是 NaN，WPF 会抛。
        if (!(s > 0)) return;

        AddLeader(layer, ox, oy, s);

        var d = _radius * 2 * s;
        var circle = new Ellipse
        {
            Width = d,
            Height = d,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, BorderWidthPx * s),
            Fill = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(circle, ox + (_center.X - _radius) * s);
        Canvas.SetTop(circle, oy + (_center.Y - _radius) * s);
        layer.Children.Add(circle);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // 矢量部分：边框 + 引线。像素放大由 AnnotationRenderer.Bake 单独贴。
        var map = Mapping(imageBounds.Width, imageBounds.Height);

        // 边框画在**裁剪后**的目标框上（退化时不画）：贴边的镜片不该露出图外的虚框。
        if (map.HasArea)
        {
            var r = Math.Min(map.Target.Width, map.Target.Height) / 2;
            dc.DrawEllipse(null, new Pen(BrushOf(_color), BorderWidthPx),
                // Rect2 只有 X/Y/Width/Height（Core 刻意不引 WPF 的 Rect），中心自己算。
                new Point(map.Target.X + map.Target.Width / 2,
                          map.Target.Y + map.Target.Height / 2),
                r, r);
        }
        else
        {
            // 退化（镜片完全在图外）：不画任何东西，别画一个 0 半径的圈。
            return;
        }

        if (_leaderTo is not Point leader) return;

        var line = MagnifierGeometry.LeaderLine(map, leader.X, leader.Y);
        if (line.Count == 0) return;
        dc.DrawLine(new Pen(BrushOf(_color), BorderWidthPx),
            new Point(line[0].X, line[0].Y),
            new Point(line[1].X, line[1].Y));
    }

    /// <summary>引线预览：与烘焙同一份几何（<see cref="MagnifierGeometry.LeaderLine"/>）。</summary>
    private void AddLeader(Canvas layer, double ox, double oy, double s)
    {        if (_leaderTo is not Point leader) return;

        // 预览时没有真实图尺寸，用「镜片方框」当临时边界——它只影响贴边裁剪，
        // 不影响引线起点落在圆上这件事（圆半径与目标框同源）。
        var map = MagnifierGeometry.FromCenter(
            _center.X, _center.Y, _radius, _factor,
            int.MaxValue, int.MaxValue);
        var line = MagnifierGeometry.LeaderLine(map, leader.X, leader.Y);
        if (line.Count == 0) return;

        var ln = new Line
        {
            X1 = ox + line[0].X * s, Y1 = oy + line[0].Y * s,
            X2 = ox + line[1].X * s, Y2 = oy + line[1].Y * s,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, BorderWidthPx * s),
            IsHitTestVisible = false,
        };
        layer.Children.Add(ln);
    }

    /// <summary>
    /// 平移镜片圆心 <c>_center</c>；<b>引线终点 <c>_leaderTo</c> 一并平移</b>
    /// （引线是镜片的一部分，只动圆心会让引线被拉长/改向），返回新实例。
    /// 半径、倍数、颜色不变。
    /// </summary>
    public override Annotation Translate(double dx, double dy)
    {
        var center = new Point(_center.X + dx, _center.Y + dy);
        var leader = _leaderTo is Point p
            ? new Point(p.X + dx, p.Y + dy)
            : (Point?)null;
        return new MagnifierAnnotation(center, _radius, _factor, _color, leader);
    }
}

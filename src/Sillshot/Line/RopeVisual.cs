using System.Windows;
using System.Windows.Media;

namespace Sillshot.Line;

/// <summary>绳子配色模式。Grey 不是"一种灰"，而是深浅双色描边——见 <see cref="RopeVisual"/> 的说明。</summary>
public enum LineTone
{
    /// <summary>亮色：白绳，适合深色桌面。</summary>
    Light,
    /// <summary>暗色：近黑绳，适合浅色桌面。</summary>
    Dark,
    /// <summary>中性灰：深灰外轮廓 + 浅灰内芯，深浅背景都看得清。</summary>
    Grey,
}

/// <summary>
/// 横贯条子的绳子。它挂在 Canvas 上，Canvas 不做拉伸测量，所以 Width/Height 必须自己设，
/// 不能像普通控件那样依赖父级给的可用空间。
///
/// 三种配色：
/// - Light：白绳（深色桌面）
/// - Dark：近黑绳（浅色桌面）
/// - Grey：**双色描边**。单根中灰在深色壁上偏暗、在浅色壁上偏亮，两边都会糊；
///   所以画两遍——先一条深灰粗线做轮廓，再叠一条浅灰细线做内芯。
///   浅色背景看深轮廓、深色背景看浅内芯，任何背景上都有对比。
/// </summary>
public sealed class RopeVisual : FrameworkElement
{
    public const double AnchorY = 30;   // 夹子中心 = 绳子穿过的位置
    public const double EdgeY = 26;     // 两端略高，视觉上像被拉直
    public const double Sag = 6;        // 段间下垂量
    public const double MaxSag = 30;    // 挂满时夹子的最大下沉量上限（配合 Height 预算）
    public const double HeightPx = 40;  // 0..Sag 足够画下整条绳

    // 深色桌面 → 白绳（半透明，免得糊成一条亮带）；浅色桌面 → 黑绳。
    private static readonly Pen LightPen = CreatePen(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF), 1.2);
    private static readonly Pen DarkPen = CreatePen(Color.FromArgb(0x7A, 0x1A, 0x1A, 0x1A), 1.2);

    // 中性灰：粗深轮廓打底 + 细浅内芯。1.2 + 0.6 = 视觉厚度接近单一 1.2 线。
    private static readonly Pen GreyOutline = CreatePen(Color.FromArgb(0xB4, 0x2E, 0x2E, 0x32), 2.4);
    private static readonly Pen GreyCore = CreatePen(Color.FromArgb(0xE6, 0xC4, 0xC4, 0xC8), 0.9);

    private Point[] _pegs = Array.Empty<Point>();
    private LineTone _tone = LineTone.Light;

    /// <summary>当前配色。</summary>
    public LineTone Tone
    {
        get => _tone;
        set
        {
            _tone = value;
            // 不做"值没变就跳过"：窗口重建后视觉状态必须每次重刷。
            InvalidateVisual();
        }
    }

    /// <summary>兼容旧调用点：true = 亮色，false = 暗色。</summary>
    public bool UseLightForeground
    {
        get => _tone == LineTone.Light;
        set => Tone = value ? LineTone.Light : LineTone.Dark;
    }

    public void Layout(double width, IReadOnlyList<double> centers)
        => Layout(width, centers, null);

    /// <summary>
    /// 布绳：centers 是每个夹子中心的 x，sags（同长度，可空）是每个夹子相对绳子带顶部
    /// 的额外下坠量（挂得多 → sag 大 → 绳子和相框一起往下沉）。sags 为空时保持旧的固定下垂。
    /// </summary>
    public void Layout(double width, IReadOnlyList<double> centers, IReadOnlyList<double>? sags)
    {
        _pegs = new Point[centers.Count];
        for (var i = 0; i < centers.Count; i++)
        {
            var sagY = sags is { Count: > 0 } ? sags[i] : Sag;
            _pegs[i] = new Point(centers[i], AnchorY + sagY);
        }
        Width = width;
        Height = AnchorY + MaxSag;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var w = Width > 0 ? Width : ActualWidth;
        if (w <= 0) return;

        var geo = BuildGeometry(w);
        geo.Freeze();

        if (_tone == LineTone.Grey)
        {
            // 先画深轮廓，再在它上面画浅内芯：正面看是一条灰线，
            // 在深色背景上内芯浮出来、在浅色背景上外轮廓浮出来。
            dc.DrawGeometry(null, GreyOutline, geo);
            dc.DrawGeometry(null, GreyCore, geo);
        }
        else
        {
            dc.DrawGeometry(null, _tone == LineTone.Light ? LightPen : DarkPen, geo);
        }
    }

    private StreamGeometry BuildGeometry(double w)
    {
        var geo = new StreamGeometry();
        using var ctx = geo.Open();

        // 绳子用"逐点采样 + 折线"画，而不是每段一个二次贝塞尔。
        // 之前每段单独算控制点（midY 加了 Sag），段与段的切线在挂点处不连续，
        // 看起来就是一段一段的折线，不平滑——这就是"架子与绳子线条不流畅"的来源。
        // 现在把整条绳按一个统一的曲线函数在 x 上密集采样（每 6px 一个点），
        // 挂载点处的 y 用 Catmull-Rom 平滑过渡，切线连续，视觉上是一条顺滑的绳。
        var points = SampleRope(w);
        if (points.Count < 2) return geo;

        ctx.BeginFigure(points[0], false, false);
        for (var i = 1; i < points.Count; i++) ctx.LineTo(points[i], true, false);

        return geo;
    }

    /// <summary>
    /// 按统一曲线采样整条绳：
    /// 1) 基线与端点固定（两端 EdgeY）；
    /// 2) 每个挂载点给出它的目标 y（含悬垂下沉）；
    /// 3) 用 Catmull-Rom 样条穿过这些点，得到切线连续的光滑曲线；
    /// 4) 以 6px 间隔采样成折线（点足够密，肉眼看不出折角，但比逐段贝塞尔便宜）。
    /// </summary>
    private List<Point> SampleRope(double w)
    {
        // 控制点：两端 + 所有挂载点，按 x 排序。
        var keys = new List<Point>(_pegs.Length + 2) { new Point(0, EdgeY) };
        keys.AddRange(_pegs.OrderBy(p => p.X));
        keys.Add(new Point(w, EdgeY));

        // Catmull-Rom 需要首尾各补一个虚拟点（线性外推即可）。
        var extended = new List<Point>(keys.Count + 2)
        {
            new(keys[0].X - (keys[1].X - keys[0].X), 2 * keys[0].Y - keys[1].Y)
        };
        extended.AddRange(keys);
        extended.Add(new Point(
            keys[^1].X + (keys[^1].X - keys[^2].X),
            2 * keys[^1].Y - keys[^2].Y));

        const double sampleStep = 6;
        var result = new List<Point>((int)(w / sampleStep) + 4);

        for (var seg = 0; seg + 3 < extended.Count; seg++)
        {
            var p0 = extended[seg];
            var p1 = extended[seg + 1];
            var p2 = extended[seg + 2];
            var p3 = extended[seg + 3];

            // 这一段在 p1..p2 之间；按 x 跨度决定采样数。
            var span = Math.Max(1, (int)Math.Ceiling((p2.X - p1.X) / sampleStep));
            for (var s = 0; s < span; s++)
            {
                var t = s / (double)span;
                result.Add(CatmullRom(p0, p1, p2, p3, t));
            }
        }

        result.Add(extended[^2]);   // 收尾到右端点
        return result;
    }

    /// <summary>标准 Catmull-Rom 样条公式（张力 0.5）。</summary>
    private static Point CatmullRom(Point p0, Point p1, Point p2, Point p3, double t)
    {
        var t2 = t * t;
        var t3 = t2 * t;

        var x = 0.5 * ((2 * p1.X) + (-p0.X + p2.X) * t
            + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2
            + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3);

        var y = 0.5 * ((2 * p1.Y) + (-p0.Y + p2.Y) * t
            + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2
            + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);

        return new Point(x, y);
    }

    private static Pen CreatePen(Color color, double thickness)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}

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
    {
        _pegs = centers.Select(c => new Point(c, AnchorY)).ToArray();
        Width = width;
        Height = HeightPx;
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

        ctx.BeginFigure(new Point(0, EdgeY), false, false);
        if (_pegs.Length == 0)
        {
            ctx.QuadraticBezierTo(new Point(w / 2, EdgeY + Sag * 2), new Point(w, EdgeY), true, false);
        }
        else
        {
            var prev = new Point(0, EdgeY);
            foreach (var peg in _pegs)
            {
                ctx.QuadraticBezierTo(new Point((prev.X + peg.X) / 2, EdgeY + Sag), peg, true, false);
                prev = peg;
            }
            ctx.QuadraticBezierTo(new Point((prev.X + w) / 2, EdgeY + Sag), new Point(w, EdgeY), true, false);
        }

        return geo;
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

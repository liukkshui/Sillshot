using System.Windows;
using System.Windows.Media;

namespace Hangline.Line;

/// <summary>
/// 横贯条子的绳子。它挂在 Canvas 上，Canvas 不做拉伸测量，所以 Width/Height 必须自己设，
/// 不能像普通控件那样依赖父级给的可用空间。
/// </summary>
public sealed class RopeVisual : FrameworkElement
{
    public const double AnchorY = 30;   // 夹子中心 = 绳子穿过的位置
    public const double EdgeY = 26;     // 两端略高，视觉上像被拉直
    public const double Sag = 6;        // 段间下垂量
    public const double HeightPx = 40;  // 0..Sag 足够画下整条绳

    private static readonly Pen RopePen = CreatePen();
    private Point[] _pegs = Array.Empty<Point>();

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

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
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
        }

        geo.Freeze();
        dc.DrawGeometry(null, RopePen, geo);
    }

    private static Pen CreatePen()
    {
        var brush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
        brush.Freeze();
        var pen = new Pen(brush, 1.2);
        pen.Freeze();
        return pen;
    }
}

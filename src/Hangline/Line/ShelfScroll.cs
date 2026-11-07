using System.Windows;
using System.Windows.Input;
using Hangline.Line;

namespace Hangline.Line;

/// <summary>
/// 横向滚动：将 滚轮 / 按住绳带拖动 / 触摸板平移 三类输入统一换算成**连续像素偏移**
/// （v0.3.2 切片 A：由 <see cref="LineWindow.ScrollByPixels"/> 接管，不再按条目步进）。
///
/// 本类只做“输入 → 像素增量换算”，不关心命中判定——命中区域（绳带 + 任一可见
/// PegView）由 <see cref="LineWindow"/> 在 dispatcher 里先判好，命中才把事件喂进来，
/// 从而把滚动限制在绳带，不碰窗口其余区域（也就不会挡任何窗口按钮）。
/// </summary>
public sealed class ShelfScroll
{
    /// <summary>滚轮一格（Delta=120）对应的像素位移。</summary>
    private const double WheelPixelsPerNotch = 60;

    private readonly LineWindow _owner;
    private Point _lastDragPos;
    private bool _dragging;

    public ShelfScroll(LineWindow owner)
    {
        _owner = owner;
    }

    /// <summary>滚轮：往上滚（Delta&gt;0）往更早内容走（偏移减小），往下反之。连续换算，不按条目跳。</summary>
    public void OnMouseWheel(MouseWheelEventArgs e)
    {
        _owner.ScrollByPixels((e.Delta / 120.0) * -WheelPixelsPerNotch);
        e.Handled = true;
    }

    /// <summary>在绳带按下开始拖动。</summary>
    public void OnDragStart(Point p)
    {
        _dragging = true;
        _lastDragPos = p;
    }

    public void OnDragMove(Point p)
    {
        if (!_dragging) return;

        // 拖动是 1:1 跟手的：手移动多少 DIP，内容就移动多少像素。
        // 向右拖（x 增大）→ 往更早的内容走（偏移减小）。
        var dx = p.X - _lastDragPos.X;
        _lastDragPos = p;
        _owner.ScrollByPixels(-dx);
    }

    public void OnDragEnd()
    {
        _dragging = false;
        // 松手后把越界偏移弹回合法区间（v0.3.2 切片的回弹由 LineWindow 负责播动画）。
        _owner.SettleScroll();
    }

    /// <summary>
    /// 触摸板两指平移：水平位移 1:1 映射到偏移。正值（内容往左，手往右）
    /// 往更早内容走；与 <see cref="OnDragMove"/> 方向约定一致。
    /// </summary>
    public void OnManipulationDelta(double translateX, ManipulationDeltaEventArgs? e)
    {
        _owner.ScrollByPixels(-translateX);
        if (e is not null)
        {
            e.Handled = true;
        }
    }

    public void OnManipulationEnd()
    {
        _owner.SettleScroll();
    }
}

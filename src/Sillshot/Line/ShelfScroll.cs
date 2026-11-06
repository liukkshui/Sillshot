using System.Windows;
using System.Windows.Input;
using Sillshot.Line;

namespace Sillshot.Line;

/// <summary>
/// 横向滚动：将 滚轮 / 按住绳带拖动 / 触摸板平移 三类输入统一换算成视口偏移
/// （<see cref="LineWindow.ViewOffset"/>），让绳子上超出 <see cref="LineWindow.VisibleCount"/>
/// 的条目能横向轮换。
///
/// 本类只做“输入 → 偏移增量换算”，不关心命中判定——命中区域（绳带 + 任一可见
/// PegView）由 <see cref="LineWindow"/> 在 dispatcher 里先判好，命中才把事件喂进来，
/// 从而把滚动限制在绳带，不碰窗口其余区域（也就不会挡任何窗口按钮）。
/// </summary>
public sealed class ShelfScroll
{
    private readonly LineWindow _owner;
    private Point _lastDragPos;
    private bool _dragging;

    /// <summary>拖动开始后累计的水平位移；达到阈值才真正翻滚，避免抖一下误触发。</summary>
    private double _dragAccum;

    public ShelfScroll(LineWindow owner)
    {
        _owner = owner;
    }

    /// <summary>滚轮：往上滚（Delta&gt;0）往更早内容走（ViewOffset 减小），往下反之。</summary>
    public void OnMouseWheel(MouseWheelEventArgs e)
    {
        _owner.ScrollBy(e.Delta > 0 ? -1 : 1);
        e.Handled = true;
    }

    /// <summary>在绳带按下开始拖动。</summary>
    public void OnDragStart(Point p)
    {
        _dragging = true;
        _lastDragPos = p;
        _dragAccum = 0;
    }

    public void OnDragMove(Point p)
    {
        if (!_dragging) return;

        // 向右拖（x 增大）→ 往更早的内容走（视口减小）。
        _dragAccum += p.X - _lastDragPos.X;
        _lastDragPos = p;

        if (_dragAccum > 20 || _dragAccum < -20)
        {
            // 每 40 DIP 翻一个条目；整数除法回落，方向保留。
            _owner.ScrollBy(-(int)Math.Round(_dragAccum / 40));
            _dragAccum = 0;
        }
    }

    public void OnDragEnd()
    {
        _dragging = false;
        _dragAccum = 0;
    }

    /// <summary>
    /// 触摸板两指平移：水平位移累计后映射到 ViewOffset。正值（内容往左，手往右）
    /// 往更早内容走；与 <see cref="OnDragMove"/> 方向约定一致。
    /// </summary>
    public void OnManipulationDelta(double translateX, ManipulationDeltaEventArgs? e)
    {
        _dragAccum += translateX;
        if (_dragAccum > 20 || _dragAccum < -20)
        {
            _owner.ScrollBy(-(int)Math.Round(_dragAccum / 40));
            _dragAccum = 0;
        }
        if (e is not null)
        {
            e.Handled = true;
        }
    }

    public void OnManipulationEnd()
    {
        _dragAccum = 0;
    }
}
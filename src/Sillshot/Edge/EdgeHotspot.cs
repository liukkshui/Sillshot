using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Edge;

/// <summary>
/// 屏幕顶边热区：光标贴到屏幕最顶端并停留一小会儿，就通知外层把条子滑出来。
///
/// 为什么不用 WPF 的 MouseEnter/MouseLeave：这个窗口是分层窗口（AllowsTransparency）+
/// 逻辑上只占 1~3 DIP 高。实测在 region/分层窗口上 WPF 的进出事件并不可靠
/// （裁掉的地方永远不产生 Enter，光标从别的窗口滑到顶部时也可能收不到），
/// 于是"到顶就弹出"会时灵时不灵。这里改成 GetCursorPos 轮询：只要光标物理坐标
/// 落在屏幕顶端那一条里，就算命中；离开就不再命中。判定完全由我们自己控制。
/// </summary>
public sealed class EdgeHotspot : IDisposable
{
    /// <summary>命中判定的厚度（物理像素）：光标 y 距离屏幕顶边不超过它就算"贴到了"。</summary>
    private const int HitBandPixels = 2;

    /// <summary>停留多久才算"想召唤条子"（毫秒）。太短会被鼠标擦过顶部误触发。</summary>
    private const int DwellMs = 120;

    private const int PollMs = 30;

    /// <summary>触发后的冷却（毫秒）：光标一直停在顶边时不重复召唤条子。</summary>
    private const int CooldownMs = 800;

    private readonly ScreenGeometry _geometry;
    private readonly DwellTimer _dwell;
    private readonly DispatcherTimer _timer;
    private bool _closed;
    /// <summary>光标当前是否已进入顶部带（用于"只 Enter 一次"，避免每帧重置 dwell 计时）。</summary>
    private bool _insideTop;
    /// <summary>上次触发的 TickCount64，用于冷却。</summary>
    private long _lastTriggerTick;

    public event Action? Triggered;

    public string DeviceName { get; init; } = "";

    public ScreenGeometry Geometry => _geometry;

    public EdgeHotspot(ScreenGeometry geometry)
    {
        _geometry = geometry;
        _dwell = new DwellTimer(new SystemClock(), TimeSpan.FromMilliseconds(DwellMs));

        _timer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(PollMs)
        };
        _timer.Tick += OnPoll;
    }

    /// <summary>该显示器是否被光标贴着顶边命中。</summary>
    public bool IsCursorAtTop()
    {
        var cursor = NativeMethods.CursorPhysical();
        if (cursor is null) return false;

        var x = cursor.Value.X;
        var y = cursor.Value.Y;
        var b = _geometry.PhysicalBounds;

        return x >= b.Left && x < b.Right
            && y >= b.Top && y < b.Top + HitBandPixels;
    }

    private void OnPoll(object? sender, EventArgs e)
    {
        if (_closed) return;

        var atTop = IsCursorAtTop();

        if (atTop)
        {
            // 只在"刚进入"时 Enter 一次，不能每帧都调 —— DwellTimer.Enter 会重置计时起点，
            // 每 30ms 重置一次就永远攒不够 DwellMs，热区也就永远不触发。
            if (!_insideTop)
            {
                _insideTop = true;
                _dwell.Enter();
            }

            if (_dwell.Tick())
            {
                // 触发后冷却：光标一直停在顶边时不能每 120ms 重复召唤，
                // 否则条子会被反复 SlideIn、动画永远重头开始。
                if (Environment.TickCount64 - _lastTriggerTick >= CooldownMs)
                {
                    _lastTriggerTick = Environment.TickCount64;
                    Log.Debug($"hotspot 命中 device={DeviceName}");
                    Triggered?.Invoke();
                }

                _insideTop = false;   // 本次已处理，离开再进来才能重新计
            }
        }
        else
        {
            _insideTop = false;
            _dwell.Leave();
        }
    }

    public void Show()
    {
        if (_closed) return;
        if (!_timer.IsEnabled) _timer.Start();
    }

    public void Hide()
    {
        if (_closed) return;
        _timer.Stop();
        _dwell.Leave();
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        _timer.Tick -= OnPoll;
    }

    public void Dispose() => Close();
}

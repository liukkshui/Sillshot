namespace Hangline.ScrollCapture;

using System.Windows.Threading;
using Hangline.Core.ScrollCapture;
using Hangline.Diagnostics;

/// <summary>自动滚动的结束原因。</summary>
public enum AutoScrollEnd
{
    /// <summary>滚到内容底部（正常完成）。</summary>
    ReachedEnd,

    /// <summary>窗口不响应滚轮（降级回手动，已拼内容保全）。</summary>
    NotScrollable,

    /// <summary>用户中止（Esc）。</summary>
    Aborted,

    /// <summary>出错。</summary>
    Failed,
}

/// <summary>
/// 自动滚动驱动（v0.4.0）：注入滚轮 → 等画面稳定 → 抓整帧 → 交给 Stitcher。
///
/// 设计要点（对照规格 §9）：
/// - 每轮先注入滚轮，再**等画面稳定**（连续 N 次几乎不动）才抓帧——
///   惯性滚动的过渡帧根本不进拼接，这是不撕图的关键。
/// - 判定逻辑（到底 / 不响应 / 自适应步长）全在 <see cref="AutoScrollPolicy"/>，
///   那是纯逻辑且已被单测覆盖；本类只负责 IO 与时序。
/// - **沿用传入的 Stitcher 实例**，所以能从用户手动滚到的位置无缝接续。
/// </summary>
public sealed class AutoScrollDriver
{
    /// <summary>一轮之间的间隔：比收敛超时略长，保证上一轮等稳后才发下一次。</summary>
    private const int RoundIntervalMs = 60;

    private readonly ScrollCaptureOptions _options;
    private readonly FrameGrabber _grabber;
    private readonly Stitcher _stitcher;
    private readonly Action<string> _status;
    private readonly Action<AutoScrollEnd> _done;

    private readonly AutoScrollPolicy _policy;

    private DispatcherTimer? _timer;
    private bool _running;
    private bool _busy;

    public AutoScrollDriver(
        ScrollCaptureOptions options,
        FrameGrabber grabber,
        Stitcher stitcher,
        Action<string> status,
        Action<AutoScrollEnd> done)
    {
        _options = options;
        _grabber = grabber;
        _stitcher = stitcher;
        _status = status;
        _done = done;
        _policy = new AutoScrollPolicy(options, grabber.Height);
    }

    public bool IsRunning => _running;

    /// <summary>
    /// 从当前已拼位置开始自动滚动。**不重新开始**——沿用传入 Stitcher 的现有 canvas。
    /// </summary>
    public void Start()
    {
        if (_running) return;

        var cx = _grabber.ScreenX + _grabber.Width / 2;
        var cy = _grabber.ScreenY + _grabber.Height / 2;

        if (!ScrollInjector.PrepareForeground(cx, cy))
        {
            _done(AutoScrollEnd.NotScrollable);
            return;
        }

        _running = true;
        _status("自动滚动中…按 Esc 可中止");

        _timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(RoundIntervalMs)
        };
        _timer.Tick += OnTick;
        _timer.Start();

        // 第一轮不等定时器，立刻开始。
        OnTick(null, EventArgs.Empty);
    }

    /// <summary>外部请求中止（Esc）。</summary>
    public void Abort()
    {
        if (!_running) return;
        Stop();
        _done(AutoScrollEnd.Aborted);
    }

    private void Stop()
    {
        _running = false;
        _timer?.Stop();
        if (_timer is not null) _timer.Tick -= OnTick;
        _timer = null;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_running || _busy) return;
        _busy = true;

        try
        {
            var cx = _grabber.ScreenX + _grabber.Width / 2;
            var cy = _grabber.ScreenY + _grabber.Height / 2;

            int dy;

            // 光标接管放在每轮内部（成对 hide/show）：用户随时能把鼠标拿回去，
            // 且任何异常都不会留下隐藏的光标（using 保证 Dispose）。
            using (var takeover = CursorTakeover.Take(cx, cy))
            {
                ScrollInjector.SendWheel(-_policy.Notches);   // 负 = 向下滚
                WaitForStable();

                var frame = _grabber.Grab();
                dy = _stitcher.Append(frame).Dy;
            }

            var result = _policy.Advance(dy);

            switch (result.Action)
            {
                case AutoRoundAction.ReachedEnd:
                    Stop();
                    _status($"已滚到底（{_stitcher.ContentHeight} px）");
                    _done(AutoScrollEnd.ReachedEnd);
                    break;

                case AutoRoundAction.NotScrollable:
                    // 降级回手动：**不动** canvas/offset/contentH，已拼内容全部保全。
                    Stop();
                    _status($"这个窗口不响应自动滚动（已拼 {_stitcher.ContentHeight} px）");
                    _done(AutoScrollEnd.NotScrollable);
                    break;

                default:
                    _status($"自动滚动中…已拼 {_stitcher.ContentHeight} px（步长 {result.NewStep} px）");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Error("自动滚动失败", ex);
            Stop();
            _done(AutoScrollEnd.Failed);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// 等待画面稳定：连续 <see cref="ScrollCaptureOptions.StableCountRequired"/> 次
    /// 采样位移都小于 <see cref="ScrollCaptureOptions.StableEpsilonPx"/> 才算稳定。
    ///
    /// 超时也算稳定——宁可继续，也不要永远卡在这里。
    /// 这里用 Thread.Sleep 是有意的：它只在本轮的短窗口内阻塞（最多 ConvergeTimeoutMs），
    /// 而抓帧/拼接本来就必须在同一线程完成（GDI DC 非线程安全）。
    /// </summary>
    private void WaitForStable()
    {
        var deadline = Environment.TickCount64 + _options.ConvergeTimeoutMs;
        var prev = CaptureProfile();
        var stable = 0;

        while (Environment.TickCount64 < deadline)
        {
            Thread.Sleep(_options.StableSampleMs);

            var cur = CaptureProfile();
            var delta = Math.Abs(BandProbe.Correlate(prev, cur, cur.Length / 2));
            if (delta < _options.StableEpsilonPx) stable++;
            else stable = 0;

            if (stable >= _options.StableCountRequired) return;
            prev = cur;
        }
    }

    private byte[] CaptureProfile()
    {
        var frame = _grabber.Grab();
        var bandH = Math.Max(8, _grabber.Height / 16);
        var bandTop = Math.Max(0, _grabber.Height / 4);
        if (bandTop + bandH > _grabber.Height) bandH = _grabber.Height - bandTop;

        var profile = new byte[bandH];
        BandProbe.GrayProfile(frame, _grabber.Width, _grabber.Height, bandTop, bandH, profile);
        return profile;
    }
}

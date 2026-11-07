namespace Hangline.ScrollCapture;

using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hangline.Core.ScrollCapture;
using Hangline.Diagnostics;
using Hangline.Interop;

/// <summary>自动滚动的结束原因。</summary>
public enum AutoEnd { ReachedEnd, NotScrollable, Aborted, Failed }

/// <summary>
/// 长截图流程（v0.4.0）：手动滚动时持续抓帧拼接，按 A 进入自动滚动。
///
/// 这是**异步**流程：Start 铺开覆盖层就返回，成品图经 onShot 回来，取消经 onCancel。
/// </summary>
public sealed class ScrollCaptureRunner
{
    private readonly ScrollOverlay _overlay = new();
    private readonly ScrollCaptureOptions _options = new();

    private FrameGrabber? _grabber;
    private Stitcher? _stitcher;
    private DispatcherTimer? _manualTimer;
    private DispatcherTimer? _autoDelay;

    private Action<BitmapSource>? _onShot;
    private Action? _onCancel;

    private byte[]? _frameBuffer;
    private ulong[]? _lastFingerprints;
    private bool _autoRunning;
    private int _step;
    private int _endRounds;

    /// <summary>自动滚动已跑轮数（保险计数）。</summary>
    private int _autoRounds;

    /// <summary>自动滚动最多跑多少轮，到点强制收工。</summary>
    private const int _autoRoundCap = 120;

    /// <summary>
    /// 全局键盘钩子：长截图期间截住 A / Enter / Esc。
    /// 用户必然会把光标移到下面的窗口去滚动，那时工具条就失去焦点——
    /// 只靠窗口焦点的话，按 A 会被下面那个程序当成文本输入（实测敲进了记事本）。
    /// </summary>
    private readonly ScrollKeyboardHook _keyboard = new();

    public ScrollCaptureRunner()
    {
        _overlay.Confirmed += OnConfirmed;
        _overlay.Cancelled += OnCancelled;
        _overlay.AutoRequested += OnAutoRequested;

        // 两个来源都接：工具条有焦点时走它，没焦点时走全局钩子。
        // 三个处理函数内部都有重入保护，重复触发不会出错。
        _keyboard.AutoRequested += OnAutoRequested;
        _keyboard.Confirmed += OnConfirmed;
        _keyboard.Cancelled += OnCancelled;
    }

    public void Start(Int32Rect rectPx, double scale, Action onShot, Action? onCancel)
        => StartCore(rectPx, scale, onShot, onCancel);

    public void Start(Int32Rect rectPx, double scale, Action<BitmapSource> onShot, Action? onCancel)
        => StartCore(rectPx, scale, onShot, onCancel);

    private void StartCore(Int32Rect rectPx, double scale, Delegate onShot, Action? onCancel)
    {
        Stop(invokeCancel: false);

        if (rectPx.Width < 32 || rectPx.Height < 32)
        {
            Log.Info($"长截图选区太小：{rectPx.Width}x{rectPx.Height}");
            onCancel?.Invoke();
            return;
        }

        _onShot = BitmapHandler(onShot);
        _onCancel = onCancel;
        _options.MaxCanvasHeight = ScrollGeometry.MaxCanvasHeight(rectPx.Width, _options.MaxCanvasHeight);

        try
        {
            _grabber = new FrameGrabber(rectPx.X, rectPx.Y, rectPx.Width, rectPx.Height);
            _stitcher = new Stitcher(rectPx.Width, _options);
            _frameBuffer = new byte[rectPx.Width * rectPx.Height * 4];
        }
        catch (Exception ex)
        {
            Log.Error("创建长截图抓帧器失败", ex);
            Stop(invokeCancel: true);
            return;
        }

        _overlay.Show(rectPx, scale);
        _keyboard.Enabled = true;   // 长截图期间接管 A / Enter / Esc
        _overlay.UpdateStatus("已抓首帧…");

        _manualTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(_options.TimerIntervalMs)
        };
        _manualTimer.Tick += OnManualTick;
        _manualTimer.Start();

        Log.Info($"长截图开始 {rectPx.Width}x{rectPx.Height}px @ ({rectPx.X},{rectPx.Y})");
    }

    /// <summary>onShot 有两个重载（Action 与 Action&lt;BitmapSource&gt;），统一成后者。</summary>
    private static Action<BitmapSource>? BitmapHandler(Delegate d) => d switch
    {
        Action<BitmapSource> withImage => withImage,
        Action _ => _ => { },          // 只关心副作用（如 AcceptCapture 内部落库）
        _ => null,
    };

    // ---------------- 手动模式 ----------------

    private void OnManualTick(object? sender, EventArgs e)
    {
        if (_autoRunning) return;   // 自动模式期间不重复抓
        if (_grabber is null || _stitcher is null || _frameBuffer is null) return;

        try
        {
            _grabber.GrabInto(_frameBuffer);

            // 只算一条**横带**（高约 H/8）来判断"画面动没动"，不要每 30ms 对全帧
            // 做逐像素指纹——那等于每帧算 46 万次混合，CPU 直接饱和，
            // 结果就是 UI 线程被占住、DispatcherTimer 排不上队（实测自动滚动按 A 后毫无反应）。
            var bandH = Math.Max(8, _grabber.Height / 8);
            var bandTop = Math.Max(0, _grabber.Height / 4);
            if (bandTop + bandH > _grabber.Height) bandH = _grabber.Height - bandTop;

            var band = RowHash.ComputeRowFingerprints(
                _frameBuffer, _grabber.Width, bandTop, bandTop + bandH, (int)(_grabber.Width * 0.06));

            var moved = _lastFingerprints is null
                ? true
                : !band.SequenceEqual(_lastFingerprints);

            if (_lastFingerprints is null || moved)
            {
                var result = _stitcher.Append(_frameBuffer);
                _lastFingerprints = band;

                switch (result.Status)
                {
                    case StitchStatus.FirstFrame:
                        _overlay.UpdateStatus($"已抓首帧（{_stitcher.ContentHeight} px）");
                        break;
                    case StitchStatus.Ok:
                        _overlay.UpdateStatus($"已拼 {_stitcher.ContentHeight} px");
                        _overlay.UpdateHint("A 一键到底 · Enter 完成 · Esc 取消");
                        break;
                    case StitchStatus.HeightLimit:
                        _overlay.UpdateStatus($"已达上限 {_stitcher.ContentHeight} px，请按 Enter 完成");
                        break;
                    case StitchStatus.NoOverlap:
                        _overlay.UpdateHint("这帧对不上，请往回滚一点再继续");
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("长截图抓帧失败", ex);
            _overlay.UpdateHint("抓帧失败：" + ex.Message);
        }
    }

    // ---------------- 自动模式 ----------------

    private void OnAutoRequested()
    {
        Log.Info($"自动滚动请求：running={_autoRunning} grabber={_grabber is not null} stitcher={_stitcher is not null}");
        if (_autoRunning || _grabber is null || _stitcher is null) return;

        _overlay.UpdateHint("即将自动滚动，请不要动鼠标键盘（按 Esc 可中止）");

        // **先停掉手动模式的抓帧定时器**：它每 30ms 抓一次全帧并算指纹，
        // 持续占满 UI 线程，下面那个 800ms 的启动定时器根本排不上队（实测永不触发）。
        // 自动模式自己按需抓帧，不需要它。
        _manualTimer?.Stop();

        _autoDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _autoDelay.Tick += (_, _) =>
        {
            _autoDelay?.Stop();
            _autoDelay = null;
            StartAuto();
        };
        _autoDelay.Start();
    }

    private void StartAuto()
    {
        if (_grabber is null || _stitcher is null) return;

        var cx = _grabber.ScreenX + _grabber.Width / 2;
        var cy = _grabber.ScreenY + _grabber.Height / 2;

        if (!PrepareForeground(cx, cy))
        {
            _overlay.UpdateHint("无法接管前台窗口，请手动滚动");
            return;
        }

        _autoRunning = true;
        _step = Math.Max(4, (int)(_grabber.Height * _options.InitialStepRatio));
        _endRounds = 0;
        _autoRounds = 0;

        Log.Info($"自动滚动开始：中心=({cx},{cy}) 帧高={_grabber.Height} 步长={_step}");

        // 自驱动：一轮做完再开下一轮，不用固定间隔的 DispatcherTimer。
        _ = RunAutoLoopAsync();
    }

    /// <summary>
    /// 自动滚动的自驱动循环（v0.4.0）。一轮彻底做完再开下一轮，直到收工或被中止。
    ///
    /// 为什么不用 DispatcherTimer 固定间隔：单轮耗时不定（收敛等待最长 700ms），
    /// 固定 60ms 间隔会让大量 tick 撞在"上一轮还没做完"上直接丢掉，
    /// 实测表现为日志停住、进程卡死。
    /// </summary>
    private async Task RunAutoLoopAsync()
    {
        while (_autoRunning)
        {
            await RunOneAutoRoundAsync();
            if (!_autoRunning) return;
            await Task.Delay(30);   // 小憩，让 UI 处理重绘与钩子
        }
    }

    private async Task RunOneAutoRoundAsync()
    {
        // 捕获成局部变量：await 之后编译器不保证字段非空，
        // 而且中途被 Stop 置空时也能安全走完这一轮。
        var grabber = _grabber;
        var stitcher = _stitcher;
        var frameBuffer = _frameBuffer;
        Log.Info($"自动轮次：running={_autoRunning} g={grabber is not null} s={stitcher is not null} fb={frameBuffer is not null}");
        if (!_autoRunning || grabber is null || stitcher is null || frameBuffer is null) return;

        try
        {
            var cx = grabber.ScreenX + grabber.Width / 2;
            var cy = grabber.ScreenY + grabber.Height / 2;

            StitchResult result;
            using (var takeover = CursorTakeover.Take(cx, cy))
            {
                var notches = Math.Max(1, _step / 48);   // 每格约 3 行、行高约 16px
                Log.Debug($"自动滚动：发送 -{notches} 格（步长 {_step}）");
                SendWheel(-notches);
                await WaitForStableAsync();
                grabber.GrabInto(frameBuffer);
                result = stitcher.Append(frameBuffer);
                Log.Debug($"自动滚动：{result.Status} dy={result.Dy} 重叠={result.OverlapRows} 内容={stitcher.ContentHeight}");
            }

            if (result.Status == StitchStatus.HeightLimit)
            {
                FinishAuto(AutoEnd.ReachedEnd, "长图已达上限，已保存当前部分");
                return;
            }

            if (Math.Abs(result.Dy) <= 3 || result.Status == StitchStatus.NoOverlap)
            {
                _endRounds++;
                if (_endRounds >= _options.EndRoundsRequired)
                {
                    FinishAuto(AutoEnd.ReachedEnd, $"已滚到底（{stitcher.ContentHeight} px）");
                }
                else
                {
                    _overlay.UpdateStatus($"自动滚动…已拼 {stitcher.ContentHeight} px");
                }
                return;
            }

            // 保险：最多跑 _autoRoundCap 轮。任何原因（内容循环、匹配异常、钩子干扰）
            // 让它停不下来时，到点强制收工，绝不让整个程序卡在这里。
            _autoRounds++;
            if (_autoRounds >= _autoRoundCap)
            {
                FinishAuto(AutoEnd.ReachedEnd, $"已自动滚 {_autoRounds} 轮，按 Enter 完成");
                return;
            }

            _endRounds = 0;

            // 自适应步长：按实际重叠调整，目标是 TargetOverlapRatio。
            var gap = grabber.Height - Math.Abs(result.Dy);
            var target = grabber.Height * _options.TargetOverlapRatio;
            _step = (int)Math.Clamp(
                _step + (gap - target) * _options.WheelGain,
                grabber.Height * 0.25,
                grabber.Height * 0.85);

            _overlay.UpdateStatus($"自动滚动…已拼 {stitcher.ContentHeight} px");
        }
        catch (Exception ex)
        {
            Log.Error("自动滚动失败", ex);
            FinishAuto(AutoEnd.Failed, "自动滚动出错，请手动滚动");
        }
    }

    private async Task WaitForStableAsync()
    {
        if (_grabber is null || _frameBuffer is null) return;

        var deadline = Environment.TickCount64 + _options.ConvergeTimeoutMs;
        var prev = CaptureProfile();
        var stable = 0;

        while (Environment.TickCount64 < deadline)
        {
            // await 而不是 Thread.Sleep：UI 线程必须保持空闲，
            // 否则 Timer 排不上队、钩子回调也进不来——实测会整段卡死。
            await Task.Delay(_options.StableSampleMs);
            var cur = CaptureProfile();

            var delta = prev.Zip(cur, (a, b) => a == b ? 0 : 1).Sum();
            if (delta <= _options.StableEpsilonPx) stable++;
            else stable = 0;

            if (stable >= _options.StableCountRequired) return;
            prev = cur;
        }
    }

    private ulong[] CaptureProfile()
    {
        if (_grabber is null || _frameBuffer is null) return Array.Empty<ulong>();
        _grabber.GrabInto(_frameBuffer);
        var band = Math.Max(8, _grabber.Height / 16);
        var top = Math.Max(0, _grabber.Height / 4);
        if (top + band > _grabber.Height) band = _grabber.Height - top;
        return RowHash.ComputeRowFingerprints(_frameBuffer, _grabber.Width, top, top + band, 0);
    }

    private void FinishAuto(AutoEnd end, string hint)
    {
        Log.Info($"自动滚动结束：{end}");
        _autoRunning = false;

        // 自动滚动收工后把手动模式的抓帧定时器接回来：
        // 用户很可能还想自己继续滚几行，或者在降级后手动滚完。
        if (_manualTimer is not null && !_manualTimer.IsEnabled) _manualTimer.Start();

        _overlay.UpdateHint(end == AutoEnd.ReachedEnd ? "Enter 完成 · Esc 取消" : hint);
        _overlay.UpdateStatus($"已拼 {_stitcher?.ContentHeight ?? 0} px");
    }

    private void SendWheel(int notches)
    {
        if (notches == 0) return;

        var count = Math.Abs(notches);
        var dir = notches > 0 ? NativeMethods.WHEEL_DELTA : -NativeMethods.WHEEL_DELTA;
        var inputs = new NativeMethods.INPUT[count];

        for (var i = 0; i < count; i++)
        {
            inputs[i].type = NativeMethods.INPUT_MOUSE;
            inputs[i].mi.dwFlags = NativeMethods.MOUSEEVENTF_WHEEL;
            inputs[i].mi.mouseData = (uint)dir;
        }

        var sent = NativeMethods.SendInput(
            (uint)inputs.Length, inputs, System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.INPUT>());
        if (sent != inputs.Length)
            throw new InvalidOperationException(
                $"SendInput 失败（发送 {sent}/{inputs.Length}）");
    }

    private static bool PrepareForeground(int px, int py)
    {
        try
        {
            NativeMethods.SetCursorPos(px, py);
            var pt = new NativeMethods.POINT { X = px, Y = py };
            var target = NativeMethods.WindowFromPoint(pt);
            if (target == IntPtr.Zero) return false;

            var root = NativeMethods.GetAncestor(target, NativeMethods.GA_ROOT);
            if (root == IntPtr.Zero) root = target;

            if (NativeMethods.GetForegroundWindow() == root) return true;
            var ok = NativeMethods.SetForegroundWindow(root);
            Log.Info($"自动滚动：目标窗口 {root}，提前台={(ok ? "成功" : "失败")}");
            return ok;
        }
        catch (Exception ex)
        {
            Log.Error("准备前台窗口失败", ex);
            return false;
        }
    }

    // ---------------- 结束 ----------------

    private void OnConfirmed()
    {
        if (_stitcher is null) { Stop(invokeCancel: true); return; }

        try
        {
            var bmp = _stitcher.ToBitmap();
            var onShot = _onShot;
            Stop(invokeCancel: false);
            Log.Info($"长截图完成：{bmp.PixelWidth}x{bmp.PixelHeight}");
            onShot?.Invoke(bmp);
        }
        catch (Exception ex)
        {
            Log.Error("生成长图失败", ex);
            Stop(invokeCancel: true);
        }
    }

    private void OnCancelled()
    {
        Log.Info("长截图取消");
        Stop(invokeCancel: true);
    }

    private void Stop(bool invokeCancel)
    {
        var cancel = _onCancel;

        _manualTimer?.Stop();
        if (_manualTimer is not null) _manualTimer.Tick -= OnManualTick;
        _manualTimer = null;

        _autoDelay?.Stop();
        _autoDelay = null;

        _autoRunning = false;

        _overlay.Close();
        _keyboard.Enabled = false;   // 立刻交还按键，别干扰用户正常操作
        _grabber?.Dispose();
        _grabber = null;
        _stitcher = null;
        _frameBuffer = null;
        _lastFingerprints = null;
        _onShot = null;
        _onCancel = null;

        if (invokeCancel) cancel?.Invoke();
    }
}

/// <summary>光标接管：移到指定位置并隐藏，Dispose 时还原。ShowCursor 是引用计数，必须成对。</summary>
public sealed class CursorTakeover : IDisposable
{
    private readonly int _savedX, _savedY;
    private bool _hidden, _disposed;

    private CursorTakeover(int sx, int sy, int tx, int ty)
    {
        _savedX = sx; _savedY = sy;
        NativeMethods.ShowCursor(false);
        _hidden = true;
        if (!NativeMethods.SetCursorPos(tx, ty))
        {
            Dispose();
            throw new InvalidOperationException("SetCursorPos 失败");
        }
    }

    public static CursorTakeover Take(int x, int y)
    {
        if (!NativeMethods.GetCursorPos(out var p)) throw new InvalidOperationException("GetCursorPos 失败");
        return new CursorTakeover(p.X, p.Y, x, y);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hidden) { NativeMethods.ShowCursor(true); _hidden = false; }
        NativeMethods.SetCursorPos(_savedX, _savedY);
    }
}

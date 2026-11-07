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
    private DispatcherTimer? _autoTimer;
    private DispatcherTimer? _autoDelay;

    private Action<BitmapSource>? _onShot;
    private Action? _onCancel;

    private byte[]? _frameBuffer;
    private ulong[]? _lastFingerprints;
    private bool _autoRunning;
    private int _step;
    private int _endRounds;

    public ScrollCaptureRunner()
    {
        _overlay.Confirmed += OnConfirmed;
        _overlay.Cancelled += OnCancelled;
        _overlay.AutoRequested += OnAutoRequested;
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

            var fingerprints = RowHash.ComputeRowFingerprints(
                _frameBuffer, _grabber.Width, 0, _grabber.Height, (int)(_grabber.Width * 0.06));

            var moved = _lastFingerprints is null
                ? true
                : fingerprints[..Math.Min(64, fingerprints.Length)]
                    .SequenceEqual(_lastFingerprints[..Math.Min(64, _lastFingerprints.Length)]) == false;

            if (_lastFingerprints is null || moved)
            {
                var result = _stitcher.Append(_frameBuffer);
                _lastFingerprints = fingerprints;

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
        if (_autoRunning || _grabber is null || _stitcher is null) return;

        _overlay.UpdateHint("即将自动滚动，请不要动鼠标键盘（按 Esc 可中止）");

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

        _autoTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(60)
        };
        _autoTimer.Tick += OnAutoTick;
        _autoTimer.Start();
        OnAutoTick(null, EventArgs.Empty);
    }

    private void OnAutoTick(object? sender, EventArgs e)
    {
        if (!_autoRunning || _grabber is null || _stitcher is null || _frameBuffer is null) return;

        try
        {
            var cx = _grabber.ScreenX + _grabber.Width / 2;
            var cy = _grabber.ScreenY + _grabber.Height / 2;

            StitchResult result;
            using (var takeover = CursorTakeover.Take(cx, cy))
            {
                SendWheel(-Math.Max(1, _step / 48));   // 每格约 3 行、行高约 16px
                WaitForStable();
                _grabber.GrabInto(_frameBuffer);
                result = _stitcher.Append(_frameBuffer);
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
                    FinishAuto(AutoEnd.ReachedEnd, $"已滚到底（{_stitcher.ContentHeight} px）");
                }
                else
                {
                    _overlay.UpdateStatus($"自动滚动…已拼 {_stitcher.ContentHeight} px");
                }
                return;
            }

            _endRounds = 0;

            // 自适应步长：按实际重叠调整，目标是 TargetOverlapRatio。
            var gap = _grabber.Height - Math.Abs(result.Dy);
            var target = _grabber.Height * _options.TargetOverlapRatio;
            _step = (int)Math.Clamp(
                _step + (gap - target) * _options.WheelGain,
                _grabber.Height * 0.25,
                _grabber.Height * 0.85);

            _overlay.UpdateStatus($"自动滚动…已拼 {_stitcher.ContentHeight} px");
        }
        catch (Exception ex)
        {
            Log.Error("自动滚动失败", ex);
            FinishAuto(AutoEnd.Failed, "自动滚动出错，请手动滚动");
        }
    }

    private void WaitForStable()
    {
        if (_grabber is null || _frameBuffer is null) return;

        var deadline = Environment.TickCount64 + _options.ConvergeTimeoutMs;
        var prev = CaptureProfile();
        var stable = 0;

        while (Environment.TickCount64 < deadline)
        {
            Thread.Sleep(_options.StableSampleMs);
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
        _autoRunning = false;
        _autoTimer?.Stop();
        if (_autoTimer is not null) _autoTimer.Tick -= OnAutoTick;
        _autoTimer = null;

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
            return NativeMethods.SetForegroundWindow(root);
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

        _autoTimer?.Stop();
        if (_autoTimer is not null) _autoTimer.Tick -= OnAutoTick;
        _autoTimer = null;
        _autoRunning = false;

        _overlay.Close();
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

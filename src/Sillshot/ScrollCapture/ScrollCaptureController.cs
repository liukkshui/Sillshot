namespace Sillshot.ScrollCapture;

using System.Windows;
using System.Windows.Threading;
using Sillshot.Core.ScrollCapture;
using Sillshot.Diagnostics;

/// <summary>
/// 长截图流程控制器（v0.4.0）：串起"选区 → 覆盖层 → 连续抓帧 → 拼接 → 出图"。
///
/// 手动模式（用户自己滚轮，程序只抓帧拼接）已完整可用。
/// 自动滚动（按 A）在本任务是**最小版本**：接管光标 → 注入一屏滚轮 → 停下；
/// 完整的收敛检测 / 自适应步长 / 到底判定在 Task 7 接入。
/// </summary>
public sealed class ScrollCaptureController
{
    private readonly ScrollOverlay _overlay = new();
    private readonly ScrollCaptureOptions _options = new();

    private FrameGrabber? _grabber;
    private Stitcher? _stitcher;
    private DispatcherTimer? _timer;
    private byte[]? _lastProfile;
    private long _lastStitchTick;

    private bool _autoRunning;
    private DispatcherTimer? _autoDelay;
    private DispatcherTimer? _autoStepTimer;

    private Action<System.Windows.Media.Imaging.BitmapSource>? _onShot;

    /// <summary>取消/中止出口：用户按 Esc、或流程异常中止时调用，调用方据此恢复条子。</summary>
    private Action? _onCancel;

    public ScrollCaptureController()
    {
        _overlay.Confirmed += OnConfirmed;
        _overlay.Cancelled += OnCancelled;
        _overlay.AutoRequested += OnAutoRequested;
    }

    /// <summary>
    /// 在选区（物理像素）上开始长截图。
    ///
    /// 这是一个**异步**流程：本方法铺开覆盖层、启动抓帧定时器后就返回，
    /// 成品图在用户按 Enter 之后经 <paramref name="onShot"/> 回来。
    /// 用户按 Esc、或流程因异常中止时，<paramref name="onCancel"/> 被调用。
    /// 两条出口**必有一个**会被触发，调用方据此恢复条子与热区。
    /// </summary>
    public void Start(
        Int32Rect rectPx,
        double scale,
        Action<System.Windows.Media.Imaging.BitmapSource> onShot,
        Action? onCancel = null)
    {
        StopInternal();

        if (rectPx.Width < 32 || rectPx.Height < 32)
        {
            Log.Info($"长截图选区太小：{rectPx.Width}x{rectPx.Height}");
            onCancel?.Invoke();
            return;
        }

        _onShot = onShot;
        _onCancel = onCancel;
        _options.MaxCanvasHeight = ScrollGeometry.MaxCanvasHeight(rectPx.Width, _options.MaxCanvasHeight);

        try
        {
            _grabber = new FrameGrabber(rectPx.X, rectPx.Y, rectPx.Width, rectPx.Height);
            _stitcher = new Stitcher(rectPx.Width, _options);
        }
        catch (Exception ex)
        {
            Log.Error("创建长截图抓帧器失败", ex);
            StopInternal();
            return;
        }

        _overlay.Show(rectPx, scale);
        _overlay.UpdateStatus("已抓首帧…");

        _timer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(_options.TimerIntervalMs)
        };
        _timer.Tick += OnTick;
        _timer.Start();

        Log.Info($"长截图开始 {rectPx.Width}x{rectPx.Height}px @ ({rectPx.X},{rectPx.Y})");
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_grabber is null || _stitcher is null) return;

        try
        {
            // 1) 先抓一条横带，判断画面有没有动（比抓整帧便宜得多）
            var frame = _grabber.Grab();
            var bandH = Math.Max(8, _grabber.Height / 16);
            var bandTop = Math.Max(0, _grabber.Height / 4);
            if (bandTop + bandH > _grabber.Height) bandH = _grabber.Height - bandTop;

            var profile = new byte[bandH];
            BandProbe.GrayProfile(frame, _grabber.Width, _grabber.Height, bandTop, bandH, profile);

            var moved = 0;
            if (_lastProfile is not null)
            {
                moved = Math.Abs(BandProbe.Correlate(_lastProfile, profile, bandH / 2));
            }
            _lastProfile = profile;

            // 2) 位移够大才拼（避免每次 tick 都做全帧匹配）
            var minShift = Math.Max(_options.MinShiftPx, (int)(_grabber.Height * _options.MinShiftRatio));
            if (_lastProfile is not null && moved < minShift && moved > 0)
            {
                var now = Environment.TickCount64;
                if (now - _lastStitchTick < 100) return;   // 刚拼过，别刷屏
            }

            var result = _stitcher.Append(frame);
            if (result.Status == StitchStatus.Ok || result.Status == StitchStatus.FirstFrame)
            {
                _lastStitchTick = Environment.TickCount64;
                _overlay.UpdateStatus(
                    $"已拼 {_stitcher.ContentHeight} px · {result.Dy} 行/帧");
            }
            else if (result.Status == StitchStatus.Failed)
            {
                _overlay.UpdateHint("这帧对不上，请往回滚一点再继续");
            }
            else if (result.Status == StitchStatus.HeightLimit)
            {
                _overlay.UpdateStatus($"已达上限 {_stitcher.ContentHeight} px，请按 Enter 完成");
                _overlay.UpdateHint("长图已达上限，已保存当前部分");
            }
        }
        catch (Exception ex)
        {
            Log.Error("长截图抓帧/拼接失败", ex);
            _overlay.UpdateHint("抓帧失败：" + ex.Message);
        }
    }

    private void OnConfirmed()
    {
        if (_stitcher is null) { StopInternal(invokeCancel: true); return; }

        try
        {
            var bmp = _stitcher.ToBitmap();
            var onShot = _onShot;
            StopInternal(invokeCancel: false);   // 成功出口：不叫 onCancel
            Log.Info($"长截图完成：{bmp.PixelWidth}x{bmp.PixelHeight}");
            onShot?.Invoke(bmp);
        }
        catch (Exception ex)
        {
            Log.Error("生成长图失败", ex);
            StopInternal(invokeCancel: true);
        }
    }

    private void OnCancelled()
    {
        Log.Info("长截图取消");
        StopInternal(invokeCancel: true);
    }

    private void OnAutoRequested()
    {
        if (_autoRunning) return;

        // 用户要求：只提示，不弹确认对话框。
        _overlay.UpdateHint("即将自动滚动，请不要动鼠标键盘（按 Esc 可中止）");

        // 给用户 ~800ms 看清提示，然后开始。用定时器，不阻塞 UI 线程。
        var delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        delay.Tick += (_, _) =>
        {
            delay.Stop();
            StartAutoScroll();
        };
        delay.Start();
        _autoDelay = delay;
    }

    /// <summary>
    /// 自动滚动的最小可用版本（v0.4.0 Task 6）：接管光标 → 滚一屏 → 停下。
    /// 完整循环（收敛检测、自适应步长、到底判定）在 Task 7。
    /// </summary>
    private void StartAutoScroll()
    {
        if (_grabber is null || _stitcher is null) return;
        if (_autoRunning) return;

        var g = _grabber;
        var cx = g.ScreenX + g.Width / 2;
        var cy = g.ScreenY + g.Height / 2;

        if (!ScrollInjector.PrepareForeground(cx, cy))
        {
            _overlay.UpdateHint("无法接管前台窗口，请手动滚动");
            return;
        }

        _autoRunning = true;
        _autoStepTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _autoStepTimer.Tick += OnAutoStep;
        _autoStepTimer.Start();
    }

    /// <summary>已经注入过多少步。最小版本滚 1 次就停。</summary>
    private int _autoSteps;

    private void OnAutoStep(object? sender, EventArgs e)
    {
        if (_grabber is null || _stitcher is null) { StopAutoScroll("已完成"); return; }

        // 最小版本：滚半步，最多 1 次就停，验证注入链通。
        try
        {
            using (var takeover = CursorTakeover.Take(
                       _grabber.ScreenX + _grabber.Width / 2,
                       _grabber.ScreenY + _grabber.Height / 2))
            {
                var linesPerNotch = 3;
                var notches = Math.Max(1,
                    (int)(_grabber.Height * _options.InitialStepRatio / (linesPerNotch * 16)));
                ScrollInjector.SendWheel(-notches);
            }

            _autoSteps++;
            _overlay.UpdateHint($"自动滚动第 {_autoSteps} 步（按 Esc 可中止）");

            if (_autoSteps >= 1)
            {
                StopAutoScroll("已滚一屏，请继续手动滚动或按 Enter 完成");
            }
        }
        catch (Exception ex)
        {
            Log.Error("自动滚动失败", ex);
            StopAutoScroll("自动滚动出错，请手动滚动");
        }
    }

    private void StopAutoScroll(string hint)
    {
        _autoStepTimer?.Stop();
        if (_autoStepTimer is not null) _autoStepTimer.Tick -= OnAutoStep;
        _autoStepTimer = null;
        _autoRunning = false;
        _overlay.UpdateHint(hint);
    }

    /// <summary>
    /// 收尾。<paramref name="invokeCancel"/> = true 表示这是「取消/中止」出口，
    /// 要通知调用方恢复条子；成功出口传 false（成品已由 onShot 交付）。
    /// </summary>
    private void StopInternal(bool invokeCancel)
    {
        var onCancel = _onCancel;

        _timer?.Stop();
        if (_timer is not null) _timer.Tick -= OnTick;
        _timer = null;

        // 自动滚动的定时器与状态必须一起清干净：漏掉任何一个都会在覆盖层关掉后继续注入滚轮。
        _autoDelay?.Stop();
        _autoDelay = null;
        _autoStepTimer?.Stop();
        if (_autoStepTimer is not null) _autoStepTimer.Tick -= OnAutoStep;
        _autoStepTimer = null;
        _autoRunning = false;
        _autoSteps = 0;

        _overlay.Close();
        _grabber?.Dispose();
        _grabber = null;
        _stitcher = null;
        _lastProfile = null;
        _onShot = null;
        _onCancel = null;

        if (invokeCancel) onCancel?.Invoke();
    }

    /// <summary>无参重载：Start 开头重置用，不触发取消回调。</summary>
    private void StopInternal() => StopInternal(invokeCancel: false);
}

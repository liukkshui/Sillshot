using System.Threading;
using System.Windows;
using System.Windows.Threading;
using Sillshot.Capture;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Edge;
using Sillshot.Hotkey;
using Sillshot.Interop;
using Sillshot.Line;
using Sillshot.Services;
using Sillshot.Tray;
using Forms = System.Windows.Forms;

namespace Sillshot;

public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIcon? _tray;
    private HotkeyService? _hotkeys;
    private ShotStore? _store;
    private LineWindow? _line;
    private readonly List<EdgeHotspot> _hotspots = new();
    private bool _capturing;

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, @"Local\Sillshot.SingleInstance", out var created);
        if (!created)
        {
            MessageBox.Show("窗拍已经在运行了。", "Sillshot", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("未捕获异常", args.Exception);
            args.Handled = true;   // 保持托盘存活
        };

        _tray = new TrayIcon();
        _tray.CaptureRequested += () => Log.Info("capture requested");
        _tray.QuitRequested += Shutdown;

        // 主屏先建一条；Task 11 的 ScreenManager 接管多屏。
        var primary = Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
        // Task 12 才把这三项搬进设置文件；现在按计划写死。
        var store = new ShotStore(
            maxShots: 20,
            ttl: TimeSpan.FromMinutes(30),
            memoryBudgetBytes: 256L * 1024 * 1024,
            clock: new SystemClock());
        _store = store;
        // 临时 PNG 只在拖出/打开截图时生成；启动清一次 24h 前的，别让缓存无限长。
        ShotDragService.CleanCache();
        var line = new LineWindow(primary, store);
        _line = line;
        _tray.ToggleLineRequested += () =>
        {
            // “显示/隐藏”：开着就滑回去，关着就滑出来。
            if (line.IsOpen) line.SlideOut();
            else line.SlideIn();
        };
        _tray.CanUndo = () => store.CanUndo;
        _tray.UndoRequested += () =>
        {
            var restored = store.Undo();
            Log.Info(restored ? "托盘撤销成功：恢复一张截图" : "托盘撤销未生效");
            if (restored) line.SlideIn();
        };
        _tray.Show();

        _hotkeys = new HotkeyService();
        _hotkeys.Pressed += id =>
        {
            Log.Info($"hotkey {id}");
            // 不要在 WndProc 里直接开 ShowDialog 的嵌套消息泵：等钩子返回后再跑。
            if (id == 1) Dispatcher.InvokeAsync(StartCapture);
        };
        if (!_hotkeys.Register(1, "Ctrl+Alt+S")) Log.Error("截图热键被占用");
        if (!_hotkeys.Register(2, "Ctrl+Alt+T")) Log.Error("切换热键被占用");

        // 每屏一个顶边热区；主屏碰边呼出条子，其余屏只记日志（Task 11 接管多屏）。
        var primaryName = primary.DeviceName;
        foreach (var screen in Forms.Screen.AllScreens)
        {
            var hotspot = new EdgeHotspot(screen);
            var deviceName = screen.DeviceName;
            if (deviceName == primaryName) hotspot.Triggered += line.SlideIn;
            else hotspot.Triggered += () => Log.Info($"hotspot triggered on {deviceName}");
            hotspot.Show();
            _hotspots.Add(hotspot);
        }

        Log.Info("Sillshot started");
    }

    /// <summary>
    /// 热键 1 / 托盘「截图」：冻结整块虚拟屏，弹覆盖层让用户框选，拿到裁剪结果后挂到绳子上。
    /// </summary>
    private void StartCapture()
    {
        // 覆盖层自己有消息泵，热键在覆盖层开着时还能再触发一次，先把重入挡住。
        if (_capturing)
        {
            Log.Debug("截图进行中，忽略重复热键");
            return;
        }
        _capturing = true;
        var lineWasVisible = false;
        try
        {
            // 冻结帧会把抓到的画面原样显示出来，所以抓之前必须先把自家的条子从屏幕上撤掉。
            if (_line is { IsVisible: true } line)
            {
                lineWasVisible = true;
                line.Hide();
                // Hide() 只改窗口可见性；等一轮 Render + 一次合成，否则冻结帧里会留下条子的残影。
                Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
                NativeMethods.DwmFlush();
            }

            var (image, x, y) = ScreenCapture.CaptureVirtualScreen();
            // 虚拟屏中心所在显示器的缩放。单屏假设；混合 DPI 多屏由 Task 11 的按屏覆盖层接管。
            var scale = Dpi.ScaleAt(x + image.PixelWidth / 2, y + image.PixelHeight / 2);
            var overlay = new CaptureOverlay(image, x, y, scale);
            var shot = overlay.ShowDialogAndCapture();
            if (shot is null)
            {
                Log.Info("截图取消");
            }
            else
            {
                Log.Info($"截图完成 {shot.PixelWidth}x{shot.PixelHeight}");
                var added = _store!.Add(shot);
                // Add 可能当场被挤掉（钉住的图占满上限/超预算）：诚实回报，别假装挂上了。
                if (!_store.Shots.Contains(added))
                {
                    Log.Error($"截图未入架：{shot.PixelWidth}x{shot.PixelHeight} 被上限/内存预算当场淘汰");
                }
                else
                {
                    // 用户得看见新图落下来。
                    _line?.SlideIn();
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("截图失败", ex);
        }
        finally
        {
            // 覆盖层关掉之后再把条子放回去。
            if (lineWasVisible) _line?.Show();
            _capturing = false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _line?.Close();
        foreach (var hotspot in _hotspots) hotspot.Dispose();
        _hotspots.Clear();
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

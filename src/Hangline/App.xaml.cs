using System.Threading;
using System.Windows;
using Hangline.Diagnostics;
using Hangline.Edge;
using Hangline.Hotkey;
using Hangline.Line;
using Hangline.Tray;
using Forms = System.Windows.Forms;

namespace Hangline;

public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIcon? _tray;
    private HotkeyService? _hotkeys;
    private LineWindow? _line;
    private readonly List<EdgeHotspot> _hotspots = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        _mutex = new Mutex(true, @"Local\Hangline.SingleInstance", out var created);
        if (!created)
        {
            MessageBox.Show("晾图已经在运行了。", "Hangline", MessageBoxButton.OK, MessageBoxImage.Information);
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
        var line = new LineWindow(primary);
        _line = line;
        _tray.ToggleLineRequested += () =>
        {
            // “显示/隐藏”：开着就滑回去，关着就滑出来。
            if (line.IsOpen) line.SlideOut();
            else line.SlideIn();
        };
        _tray.Show();

        _hotkeys = new HotkeyService();
        _hotkeys.Pressed += id => Log.Info($"hotkey {id}");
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

        Log.Info("Hangline started");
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

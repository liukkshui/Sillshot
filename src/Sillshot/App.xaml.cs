using System.Threading;
using System.Windows;
using Sillshot.Diagnostics;
using Sillshot.Edge;
using Sillshot.Hotkey;
using Sillshot.Tray;
using Forms = System.Windows.Forms;

namespace Sillshot;

public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIcon? _tray;
    private HotkeyService? _hotkeys;
    private readonly List<EdgeHotspot> _hotspots = new();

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
        _tray.ToggleLineRequested += () => Log.Info("toggle line requested");
        _tray.QuitRequested += Shutdown;
        _tray.Show();

        _hotkeys = new HotkeyService();
        _hotkeys.Pressed += id => Log.Info($"hotkey {id}");
        if (!_hotkeys.Register(1, "Ctrl+Alt+S")) Log.Error("截图热键被占用");
        if (!_hotkeys.Register(2, "Ctrl+Alt+T")) Log.Error("切换热键被占用");

        // 每屏一个顶边热区；先接到日志，Task 4 起改为呼出条子。
        foreach (var screen in Forms.Screen.AllScreens)
        {
            var hotspot = new EdgeHotspot(screen);
            var deviceName = screen.DeviceName;
            hotspot.Triggered += () => Log.Info($"hotspot triggered on {deviceName}");
            hotspot.Show();
            _hotspots.Add(hotspot);
        }

        Log.Info("Sillshot started");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        foreach (var hotspot in _hotspots) hotspot.Dispose();
        _hotspots.Clear();
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

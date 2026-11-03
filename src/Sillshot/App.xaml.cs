using System.Threading;
using System.Windows;
using Sillshot.Diagnostics;
using Sillshot.Hotkey;
using Sillshot.Tray;

namespace Sillshot;

public partial class App : Application
{
    private Mutex? _mutex;
    private TrayIcon? _tray;
    private HotkeyService? _hotkeys;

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

        Log.Info("Sillshot started");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _hotkeys?.Dispose();
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

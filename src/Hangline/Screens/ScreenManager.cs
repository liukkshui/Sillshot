using System.Windows.Interop;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Diagnostics;
using Hangline.Edge;
using Hangline.Interop;
using Hangline.Line;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Hangline.Screens;

/// <summary>
/// 每块显示器一条 LineWindow + 一个 EdgeHotspot。
/// 显示器拓扑或缩放的三个来源（SystemEvents 两个事件 + WM_DISPLAYCHANGE 广播）
/// 共用 300ms 防抖：一次变化只重建一次，不闪、不抢焦点。
/// </summary>
public sealed class ScreenManager : IDisposable
{
    public const int RebuildDebounceMs = 300;

    private readonly ShotStore _store;
    private readonly Dispatcher _dispatcher;
    private readonly List<LineWindow> _lines = new();
    private readonly List<EdgeHotspot> _hotspots = new();
    private readonly DispatcherTimer _rebuildTimer;
    private readonly HwndSource _screenSink;
    private bool _disposed;

    public ScreenManager(ShotStore store)
    {
        _store = store;
        _dispatcher = Dispatcher.CurrentDispatcher;
        _rebuildTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(RebuildDebounceMs)
        };
        _rebuildTimer.Tick += OnRebuildTick;

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // 顶层隐藏窗口才能收到 WM_DISPLAYCHANGE 广播；message-only 窗口收不到。
        _screenSink = new HwndSource(new HwndSourceParameters("HanglineScreenSink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        });
        _screenSink.AddHook(OnScreenMessage);

        Rebuild();
    }

    public IReadOnlyList<LineWindow> Lines => _lines;
    public LineWindow? PrimaryLine => _lines.FirstOrDefault(l => l.IsPrimary) ?? _lines.FirstOrDefault();
    public int HotspotCount => _hotspots.Count;

    /// <summary>任一块屏的顶边热区被悬停时触发，参数是该屏的条子。</summary>
    public event Action<LineWindow>? LineRequested;

    public event Action? ScreensChanged;

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        ScheduleRebuild("DisplaySettingsChanged");

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // .NET 的 UserPreferenceCategory 没有 Display；显示/主题变化实际落在 Desktop 上。
        // 不监听 General：剪贴板等操作会频繁广播 General，重建代价太大。
        if (e.Category == UserPreferenceCategory.Desktop)
            ScheduleRebuild($"UserPreferenceChanged({e.Category})");
    }

    private IntPtr OnScreenMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_DISPLAYCHANGE) ScheduleRebuild("WM_DISPLAYCHANGE");
        else if (msg == NativeMethods.WM_SETTINGCHANGE && wParam.ToInt32() == NativeMethods.SPI_SETLOGICALDPIOVERRIDE)
            ScheduleRebuild("WM_SETTINGCHANGE(SPI_SETLOGICALDPIOVERRIDE)");
        return IntPtr.Zero;
    }

    private void OnRebuildTick(object? sender, EventArgs e)
    {
        _rebuildTimer.Stop();
        Rebuild();
    }

    private void ScheduleRebuild(string reason)
    {
        if (_disposed) return;
        if (!_dispatcher.CheckAccess())
        {
            // SystemEvents 的回调在它自己的线程上，重建必须回 UI 线程。
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => ScheduleRebuild(reason)));
            return;
        }

        Log.Debug($"屏幕变化：{reason}，{RebuildDebounceMs}ms 后重建");
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    /// <summary>按当前 Screen.AllScreens 重建全部条子和热区；原来展开的线重建后仍展开。</summary>
    public void Rebuild()
    {
        if (_disposed) return;
        _rebuildTimer.Stop();

        var openDevices = _lines
            .Where(l => l.IsOpen)
            .Select(l => l.DeviceName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var primaryName = Forms.Screen.PrimaryScreen?.DeviceName ?? "";
        var screens = Forms.Screen.AllScreens;

        DisposeAll();

        foreach (var screen in screens)
        {
            var geometry = MonitorGeometry.For(screen);
            var line = new LineWindow(geometry, _store)
            {
                DeviceName = screen.DeviceName,
                IsPrimary = string.Equals(screen.DeviceName, primaryName, StringComparison.OrdinalIgnoreCase)
            };
            var hotspot = new EdgeHotspot(geometry) { DeviceName = screen.DeviceName };
            hotspot.Triggered += () => LineRequested?.Invoke(line);

            _lines.Add(line);
            _hotspots.Add(hotspot);
            hotspot.Show();
        }

        Log.Info(
            $"屏幕重建完成：{screens.Length} 块屏 / {_lines.Count} 条线 / {_hotspots.Count} 个热区 " +
            $"primary={primaryName}" +
            (openDevices.Count > 0 ? $" 恢复展开={string.Join(",", openDevices)}" : ""));

        foreach (var line in _lines)
        {
            if (openDevices.Contains(line.DeviceName)) line.ShowRestored();
        }

        ScreensChanged?.Invoke();
    }

    private void DisposeAll()
    {
        foreach (var line in _lines) line.Dispose();
        _lines.Clear();
        foreach (var hotspot in _hotspots) hotspot.Dispose();
        _hotspots.Clear();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _rebuildTimer.Stop();
        _rebuildTimer.Tick -= OnRebuildTick;

        // SystemEvents 持有强引用：不退订会把进程（和它的隐藏窗口线程）一直吊住。
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;

        _screenSink.RemoveHook(OnScreenMessage);
        _screenSink.Dispose();

        DisposeAll();
    }
}

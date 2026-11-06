using System.Windows.Interop;
using System.Windows.Threading;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Edge;
using Sillshot.Interop;
using Sillshot.Line;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Sillshot.Screens;

/// <summary>
/// 每块显示器一条 LineWindow + 一个 EdgeHotspot。
/// 显示器拓扑或缩放的三个来源（SystemEvents 两个事件 + WM_DISPLAYCHANGE 广播）
/// 共用 300ms 防抖：一次变化只重建一次，不闪、不抢焦点。
/// 截图覆盖层打开期间暂停重建并隐藏热区，结束后只补一次。
/// </summary>
public sealed class ScreenManager : IDisposable
{
    public const int RebuildDebounceMs = 300;
    private const int SinkSize = 1;

    private readonly ShotStore _store;
    private readonly bool _allowTempFiles;
    private PegOptions _pegOptions;
    private string _lineColorMode;
    private int _visibleCount = 5;
    private readonly Dispatcher _dispatcher;
    private readonly List<LineWindow> _lines = new();
    private readonly List<EdgeHotspot> _hotspots = new();
    private readonly DispatcherTimer _rebuildTimer;
    private readonly HwndSource _screenSink;
    private bool _disposed;
    private bool _suspended;
    private bool _rebuildPending;
    private bool _pendingForce;
    private bool _hasTopology;
    private string _topology = "";

    public ScreenManager(ShotStore store, bool allowTempFiles = true, string lineColorMode = LineColorModeValue.Auto, int visibleCount = 5, PegOptions? pegOptions = null)
    {
        _store = store;
        _allowTempFiles = allowTempFiles;
        _pegOptions = pegOptions ?? PegOptions.Default;
        _lineColorMode = LineColorModeValue.Normalize(lineColorMode);
        _visibleCount = Math.Clamp(visibleCount, 1, 20);
        _dispatcher = Dispatcher.CurrentDispatcher;
        _rebuildTimer = new DispatcherTimer(DispatcherPriority.Normal, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(RebuildDebounceMs)
        };
        _rebuildTimer.Tick += OnRebuildTick;

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // 顶层隐藏窗口才能收到 WM_DISPLAYCHANGE 广播；message-only 窗口收不到。
        // HwndSourceParameters 的 Width/Height 只是建议值，创建后再用 SetWindowPos 钉成 1x1。
        _screenSink = new HwndSource(new HwndSourceParameters("SillshotScreenSink")
        {
            Width = SinkSize,
            Height = SinkSize,
            WindowStyle = 0
        });
        _screenSink.AddHook(OnScreenMessage);
        NativeMethods.SetWindowPos(
            _screenSink.Handle, IntPtr.Zero, 0, 0, SinkSize, SinkSize,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER);

        Rebuild();
    }

    /// <summary>改配色模式：下一次重建时生效（配色的窗口属性是 init-only）。</summary>
    public void SetLineColorMode(string mode) => _lineColorMode = LineColorModeValue.Normalize(mode);

    /// <summary>
    /// 改相框高度上限 / 便笺字体字号：这些值在 PegView 构造时算进尺寸，只能重建窗口才生效。
    /// 调用方负责随后 Rebuild(force: true)（拓扑没变也要重建，所以必须 force）。
    /// </summary>
    public void SetPegOptions(PegOptions options) => _pegOptions = options;

    /// <summary>改「每屏显示数」：即时推进每一条线（当前线就重排，后续重建沿用新值）。</summary>
    public void SetVisibleCount(int count)
    {
        _visibleCount = Math.Clamp(count, 1, 20);
        foreach (var line in _lines) line.SetVisibleCount(_visibleCount);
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

        if (_suspended)
        {
            // 覆盖层开着时不能拆窗口：把这次变化并进“截图结束后重建一次”。
            _rebuildPending = true;
            Log.Debug($"屏幕变化：{reason}，截图结束后再重建");
            return;
        }

        Log.Debug($"屏幕变化：{reason}，{RebuildDebounceMs}ms 后重建");
        _rebuildTimer.Stop();
        _rebuildTimer.Start();
    }

    /// <summary>截图覆盖层打开：暂停重建并隐藏所有热区，免得热区压在覆盖层上面。</summary>
    public void SuspendForCapture()
    {
        if (_disposed) return;
        _suspended = true;
        _rebuildTimer.Stop();
        foreach (var hotspot in _hotspots) hotspot.Hide();
        Log.Debug("截图开始：暂停屏幕重建，隐藏全部热区");
    }

    /// <summary>截图结束：恢复热区；期间攒下的变化只重建一次。</summary>
    public void ResumeAfterCapture()
    {
        if (_disposed) return;
        _suspended = false;

        var pending = _rebuildPending;
        var force = _pendingForce;
        _rebuildPending = false;
        _pendingForce = false;

        if (pending) Rebuild(force);
        // 拓扑没变时 Rebuild 会跳过；这里兜底把（隐藏过的）热区放回来。Show 对已显示窗口是 no-op。
        ShowHotspots();
        Log.Debug($"截图结束：恢复热区{(pending ? "，已处理延迟的屏幕重建" : "")}");
    }

    /// <summary>
    /// 按当前 Screen.AllScreens 重建全部条子和热区；原来展开的线重建后仍展开。
    /// 先建好新窗口再换掉旧窗口：中途抛异常时旧窗口还在，不会留下 0 条线 / 0 热区。
    /// </summary>
    /// <param name="force">拓扑没变也强制重建（仅调试热键使用）。</param>
    public void Rebuild(bool force = false)
    {
        if (_disposed) return;
        if (_suspended)
        {
            _rebuildPending = true;
            _pendingForce |= force;
            Log.Debug("截图进行中：屏幕重建延后");
            return;
        }
        _rebuildTimer.Stop();

        var screens = Forms.Screen.AllScreens;
        var primaryName = Forms.Screen.PrimaryScreen?.DeviceName ?? "";
        var topology = DescribeTopology(screens);
        if (!force && _hasTopology && string.Equals(topology, _topology, StringComparison.Ordinal))
        {
            // 壁纸/主题变化也会走 Desktop：拓扑和缩放都没变就别拆窗口。
            Log.Debug($"屏幕拓扑未变化，跳过重建：{topology}");
            return;
        }

        var openDevices = _lines
            .Where(l => l.IsOpen)
            .Select(l => l.DeviceName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var newLines = new List<LineWindow>(screens.Length);
        var newHotspots = new List<EdgeHotspot>(screens.Length);
        try
        {
            foreach (var screen in screens)
            {
                var geometry = MonitorGeometry.For(screen);
                // 每屏一条线 + 一个顶边热区，两者同生同灭。
                // （不再有独立底板窗：条子直接浮在桌面上，背景保持完全透明。）
                var line = new LineWindow(geometry, _store, _pegOptions)
                {
                    DeviceName = screen.DeviceName,
                    IsPrimary = string.Equals(screen.DeviceName, primaryName, StringComparison.OrdinalIgnoreCase),
                    AllowTempFiles = _allowTempFiles,
                    LineColorMode = _lineColorMode,
                    VisibleCount = _visibleCount
                };
                var hotspot = new EdgeHotspot(geometry) { DeviceName = screen.DeviceName };
                hotspot.Triggered += () => LineRequested?.Invoke(line);

                newLines.Add(line);
                newHotspots.Add(hotspot);
            }
        }
        catch (Exception ex)
        {
            Log.Error("屏幕重建失败，保留现有窗口", ex);
            foreach (var line in newLines) line.Dispose();
            foreach (var hotspot in newHotspots) hotspot.Dispose();
            return;
        }

        var oldLines = _lines.ToList();
        var oldHotspots = _hotspots.ToList();
        _lines.Clear();
        _lines.AddRange(newLines);
        _hotspots.Clear();
        _hotspots.AddRange(newHotspots);

        foreach (var line in oldLines) line.Dispose();
        foreach (var hotspot in oldHotspots) hotspot.Dispose();
        ShowHotspots();

        _topology = topology;
        _hasTopology = true;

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

    private static string DescribeTopology(Forms.Screen[] screens)
    {
        return string.Join("|", screens
            .OrderBy(s => s.DeviceName, StringComparer.OrdinalIgnoreCase)
            .Select(screen =>
            {
                var bounds = screen.Bounds;
                var geometry = MonitorGeometry.For(screen);
                return $"{screen.DeviceName}:{bounds.Left},{bounds.Top},{bounds.Width},{bounds.Height}" +
                       $"@{geometry.Scale:0.###}";
            }));
    }

    private void ShowHotspots()
    {
        foreach (var hotspot in _hotspots) hotspot.Show();
    }

    /// <summary>全屏/锁屏/会话断开时禁用全部热区（复用 Hide/Show，不新增开关逻辑）。</summary>
    public void SetHotspotsEnabled(bool enabled)
    {
        foreach (var hotspot in _hotspots)
        {
            if (enabled) hotspot.Show();
            else hotspot.Hide();
        }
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

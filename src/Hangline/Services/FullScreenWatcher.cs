using System.Runtime.InteropServices;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Diagnostics;

namespace Hangline.Services;

/// <summary>
/// 前台是否处于全屏（D3D 全屏）或演示模式。靠托盘的 DispatcherTimer 每 800ms
/// 轮询一次 SHQueryUserNotificationState，状态跨过阈值才抛 Changed。
/// </summary>
public sealed class FullScreenWatcher : IDisposable
{
    private readonly DispatcherTimer _timer;
    private bool _current;

    /// <summary>true = 前台处于全屏/演示模式，应把条子收起来。</summary>
    public bool IsFullScreen => _current;

    public event Action<bool>? Changed;

    public FullScreenWatcher()
    {
        _current = IsFullScreenNow();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _timer.Tick += (_, _) =>
        {
            var now = IsFullScreenNow();
            if (now == _current) return;
            _current = now;
            Changed?.Invoke(now);
        };
        _timer.Start();
    }

    public static bool IsFullScreenNow()
    {
        var hr = SHQueryUserNotificationState(out var state);
        if (hr != 0) return false;
        return NotificationState.IsFullScreen(state);
    }

    /// <summary>succeeded=S_OK(0)；state 只在成功时有意义。</summary>
    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>
    /// 调试开关（--debug-fullscreen / Ctrl+Alt+F8）：在生产轮询之外强制翻转当前状态并触发
    /// Changed，用于在无法真进全屏/演示模式的机器上手动验证热点隐藏与条子收起。非调试路径不使用。
    /// </summary>
    public void Force(bool fullScreen)
    {
        if (fullScreen == _current) return;
        _current = fullScreen;
        Log.Info($"debug-fullscreen 强制全屏状态={fullScreen}");
        Changed?.Invoke(fullScreen);
    }

    public void Dispose() => _timer.Stop();
}
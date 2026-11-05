using Hangline.Core;
using Microsoft.Win32;

namespace Hangline.Services;

/// <summary>
/// 会话切换（锁屏/解锁、控制台与远程会话断开/连上）。用 SystemEvents 不减实例化成本，
/// 但必须在退出时退订：静态事件持有强引用，不退订进程退出后仍被吊住。
/// </summary>
public sealed class SessionWatcher : IDisposable
{
    public event Action? Locked;
    public event Action? Unlocked;

    public SessionWatcher() => SystemEvents.SessionSwitch += OnSessionSwitch;

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        if (SessionSwitchClassifier.IsLocked(e.Reason)) Locked?.Invoke();
        else if (SessionSwitchClassifier.IsUnlocked(e.Reason)) Unlocked?.Invoke();
    }

    public void Dispose() => SystemEvents.SessionSwitch -= OnSessionSwitch;
}
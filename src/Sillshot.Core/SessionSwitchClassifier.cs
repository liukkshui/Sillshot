using Microsoft.Win32;

namespace Sillshot.Core;

/// <summary>
/// 把 SystemEvents.SessionSwitchReason 归成「上锁/断开」还是「解锁/连上」。
/// 纯逻辑（不订阅任何事件），独立于 SessionWatcher 以便测试。
/// </summary>
public static class SessionSwitchClassifier
{
    public static bool IsLocked(SessionSwitchReason reason) =>
        reason is SessionSwitchReason.SessionLock
            or SessionSwitchReason.ConsoleDisconnect
            or SessionSwitchReason.RemoteDisconnect;

    public static bool IsUnlocked(SessionSwitchReason reason) =>
        reason is SessionSwitchReason.SessionUnlock
            or SessionSwitchReason.ConsoleConnect
            or SessionSwitchReason.RemoteConnect;
}

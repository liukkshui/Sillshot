namespace Sillshot.Core;

/// <summary>
/// 把 SHQueryUserNotificationState 的返回状态映射成「前台是否在全屏/演示模式下」。
/// 纯逻辑，与 Win32/PInvoke 解耦，方便在 Core 测试里覆盖。
/// </summary>
public static class NotificationState
{
    // QUNS_RUNNING_D3D_FULL_SCREEN = 3（Vista+ 稳定值）, QUNS_PRESENTATION_MODE = 4
    public const int RunningD3DFullScreen = 3;
    public const int PresentationMode = 4;

    /// <summary>传入 SHQueryUserNotificationState 返回的状态值，判断前台是否属于「需要收起条子」的一类。</summary>
    public static bool IsFullScreen(int state) =>
        state == RunningD3DFullScreen || state == PresentationMode;
}

using System.Text;

namespace Hangline.Tray;

/// <summary>
/// 通知区域（系统托盘）的只读探针（v0.5.0 排障用）。
///
/// 为什么需要它：<c>NotifyIcon.Visible = true</c> 失败时 WinForms 不抛异常也不返回失败，
/// 光看代码无法区分「注册被拒」「图标被折叠」「explorer 正在重建」这几种情况。
/// 这个探针把能在本机直接观测的事实抓出来写进日志，让排障有依据。
///
/// 只做只读查询：FindWindow / FindWindowEx / GetWindowLong，不改任何系统状态。
/// </summary>
internal static class NativeTrayProbe
{
    private const string ShellTrayWnd = "Shell_TrayWnd";
    private const string TrayNotifyWnd = "TrayNotifyWnd";
    private const string SysPager = "SysPager";
    private const string ToolbarWindow32 = "ToolbarWindow32";

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string? windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    /// <summary>
    /// 描述当前通知区域的结构状态。
    ///
    /// 成功返回 <c>true</c> 并给出可读描述；<c>false</c> 表示连最基本的探测都失败
    /// （调用方据此只在日志里记一句"探测失败"，不影响程序运行）。
    /// </summary>
    public static bool TryDescribe(out string detail)
    {
        detail = string.Empty;
        try
        {
            var tray = FindWindow(ShellTrayWnd, null);
            if (tray == IntPtr.Zero)
            {
                detail = "Shell_TrayWnd 未找到 —— 当前会话没有任务栏（explorer 未运行或在重启）";
                return true;
            }

            var notify = FindWindowEx(tray, IntPtr.Zero, TrayNotifyWnd, null);
            if (notify == IntPtr.Zero)
            {
                detail = "TrayNotifyWnd 未找到 —— 通知区域可能正在重建";
                return true;
            }

            // SysPager 是 Win7 时代的容器；Win10/11 上通常为 0，不能当成故障。
            var pager = FindWindowEx(notify, IntPtr.Zero, SysPager, null);

            // 真正承载图标的是 ToolbarWindow32，它可能直接挂在 notify 下，也可能在 pager 下。
            var toolbar = FindWindowEx(notify, IntPtr.Zero, ToolbarWindow32, null);
            if (toolbar == IntPtr.Zero && pager != IntPtr.Zero)
            {
                toolbar = FindWindowEx(pager, IntPtr.Zero, ToolbarWindow32, null);
            }

            var sb = new StringBuilder();
            sb.Append($"Shell_TrayWnd=0x{tray.ToInt64():X} TrayNotifyWnd=0x{notify.ToInt64():X}");
            sb.Append($" SysPager=0x{pager.ToInt64():X}");
            sb.Append($" 图标Toolbar={(toolbar != IntPtr.Zero ? $"0x{toolbar.ToInt64():X}" : "未找到")}");
            sb.Append($" notify有效={IsWindow(notify)}");

            detail = sb.ToString();
            return true;
        }
        catch (Exception ex)
        {
            detail = $"探测异常：{ex.GetType().Name}";
            return false;
        }
    }
}

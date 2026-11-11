namespace Hangline.Capture;

using System.Runtime.InteropServices;
using System.Text;
using Hangline.Core;
using Hangline.Diagnostics;

/// <summary>光标处嗅探到的区域（物理像素，屏幕绝对坐标）。</summary>
public readonly record struct SniffedRegion(
    int X,
    int Y,
    int Width,
    int Height,
    int ProcessId,
    string ControlTypeName,
    string Label);

/// <summary>
/// 窗口/控件自动嗅探（v0.5.0 重写：改为 QQ 截图的原生路线）。
///
/// **为什么放弃 UI Automation**
/// v0.4.1 用 <c>AutomationElement.FromPoint</c>，能精确到控件级，听起来更好。
/// 但实测在 125% DPI 的机器上，UIA 对**任何坐标**都只返回桌面（<c>SysListView32</c>，
/// 且 BoundingRectangle 是 2360x1640 而实际屏幕 1349x937）——UIA 服务的坐标空间与
/// 当前桌面不一致，这条通道必然返回 null，功能等于失效。
///
/// **QQ 截图怎么做的**（逆向 <c>QQScreenShot\BinRelease-x64\GF.dll</c> 得到）
/// QQ 截图模块未加壳，符号表里能读到完整实现骨架：
/// <code>
/// J  GF::Util::TopFrameInfoFromPoint(IGFFrame*, const POINT*, tagFrameInfo*)
/// J  GF::Util::TopFrameFromPoint(IGFFrame*, const POINT*, IGFFrame**)
/// void GF::Util::FindDomodalChildren(HWND, std::vector&lt;HWND&gt;&amp;)
/// J  GFSpyFuncHelper::GetWindowByHWnd(HWND, IGFPopupWin**)
/// </code>
/// 它导入的是 <c>WindowFromPoint</c> + <c>GetClassNameW</c> + <c>OLEACC</c>（MSAA），
/// **完全不碰 UIAutomationCore**。坐标换算由它自己的 DPI 子系统完成：
/// <code>
/// CDPIScaleIgnoreHelper / CDPIScaleIgnoreResetHelper
/// GetDPIScale / GetDPIX / GetDPIY / GetRealDPIX / GetRealDPIY
/// ScalePOINT / ScaleRECT / ScaleSIZE / UnscalePOINT / UnscaleRECT
/// ScreenPoint2ClientPoint
/// </code>
///
/// 本类按同一条路线重写：<c>WindowFromPoint</c> 找窗口 → <c>GetAncestor</c> 上溯根窗口
/// → <c>DwmGetWindowAttribute</c> 取不含阴影的可见边界 → 调用方按 DPI 自己换算。
/// 精度到「窗口」级（拿不到控件级），但**不依赖任何系统服务的状态**。
///
/// 线程约束：本类只调 Win32，没有 apartment 限制，但仍在 UI 线程调用（覆盖层的鼠标处理）。
/// </summary>
public static class WindowSniffer
{
    /// <summary>可采纳区域的最小边长（物理像素）。</summary>
    private const int MinSizePx = 24;

    /// <summary>命中面积超过整屏这个比例就当没命中（桌面/满屏窗口没有框选价值）。</summary>
    private const double MaxScreenCoverage = 0.8;

    /// <summary>最近一次嗅探用到的窗口类名（诊断用）。</summary>
    public static string? LastClassName { get; private set; }

    /// <summary>最近一次嗅探的拒绝原因（诊断用）；命中时为 null。</summary>
    public static string? LastRejectReason { get; private set; }

    /// <summary>
    /// 嗅探 (<paramref name="x"/>, <paramref name="y"/>) 处的窗口区域。
    /// 坐标是**物理像素的屏幕绝对坐标**。
    ///
    /// 取不到、太小、占满整屏、属于自身进程、或者是桌面/任务栏时返回 null。
    /// </summary>
    /// <param name="x">光标 X（物理像素，屏幕绝对坐标）。</param>
    /// <param name="y">光标 Y（物理像素，屏幕绝对坐标）。</param>
    /// <param name="selfProcessId">本进程 pid，用于排除嗅到自己。</param>
    public static SniffedRegion? Probe(int x, int y, int selfProcessId)
    {
        LastClassName = null;
        LastRejectReason = null;

        try
        {
            var point = new POINT { X = x, Y = y };
            var hwnd = WindowFromPoint(point);
            if (hwnd == IntPtr.Zero)
            {
                LastRejectReason = "WindowFromPoint 返回 0";
                return null;
            }

            // 上溯到根窗口：WindowFromPoint 可能返回子控件（按钮、输入框），
            // 我们要的是「窗口」这一级的框。对应 QQ 的 TopFrameFromPoint。
            var root = GetAncestor(hwnd, GA_ROOT);
            if (root == IntPtr.Zero) root = hwnd;

            GetWindowThreadProcessId(root, out var pid);
            if (pid == (uint)selfProcessId)
            {
                LastRejectReason = "命中自身进程";
                return null;
            }

            var className = GetClassNameString(root);
            var title = GetWindowTextString(root);
            LastClassName = className;

            // 桌面与任务栏不是可框选的目标：框它们等于框整屏。
            if (IsDesktopOrShell(className))
            {
                LastRejectReason = $"桌面/外壳窗口 ({className})";
                return null;
            }

            if (!TryGetVisibleBounds(root, out var rect))
            {
                LastRejectReason = "取窗口边界失败";
                return null;
            }

            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;

            if (w < MinSizePx || h < MinSizePx)
            {
                LastRejectReason = $"区域太小 {w}x{h}";
                return null;
            }

            if (CoversScreen(w, h))
            {
                LastRejectReason = $"覆盖整屏 {w}x{h}";
                return null;
            }

            return new SniffedRegion(
                rect.Left, rect.Top, w, h,
                (int)pid,
                "window:" + className,
                title);
        }
        catch (Exception ex)
        {
            // 任何 P/Invoke 意外都不能冒泡到覆盖层的鼠标处理里。
            LastRejectReason = ex.GetType().Name;
            Log.Debug($"嗅探窗口失败: {ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>
    /// 是否是桌面 / 任务栏这类「外壳」窗口。
    ///
    /// 这些窗口覆盖整屏或整条边，采纳它们等于没框选。类名来自实测：
    /// <c>Progman</c> / <c>WorkerW</c> 是桌面，<c>Shell_TrayWnd</c> 是任务栏。
    /// QQ 的 <c>FindDomodalChildren</c> 也做类似的排除。
    /// </summary>
    private static bool IsDesktopOrShell(string className) => className switch
    {
        "Progman" => true,
        "WorkerW" => true,
        "Shell_TrayWnd" => true,
        "Shell_SecondaryTrayWnd" => true,
        "SysListView32" => true,
        _ => false,
    };

    /// <summary>
    /// 该区域是否覆盖了整屏的大部分。
    ///
    /// ⚠ **必须用物理像素的屏幕尺寸**。<c>GetSystemMetrics(SM_CXSCREEN)</c> 返回的是
    /// **逻辑像素**（受 DPI 缩放影响：125% 下 1920 的屏报 1536），而窗口矩形来自
    /// DWM/GetWindowRect，是**物理像素**。两者直接相比会高估比例——实测在 125% 的
    /// 机器上一个 1920x1080 的普通最大化窗口会被算成 96% 覆盖率而误判成"整屏"，
    /// 结果是黄框永远不出现。
    ///
    /// 正确做法：优先 <c>GetSystemMetricsForDpi(SM_CXSCREEN, dpi)</c> 拿物理值；
    /// 拿不到再退回 <c>EnumDisplayMonitors</c> 的 rcMonitor（本身就是物理像素）。
    /// </summary>
    private static bool CoversScreen(int w, int h)
    {
        try
        {
            var (screenW, screenH) = GetPhysicalScreenSize();
            if (screenW <= 0 || screenH <= 0) return false;

            return (double)w * h / ((double)screenW * screenH) > MaxScreenCoverage;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 取主显示器的**物理像素**尺寸。
    ///
    /// 这条路必须是物理像素：<c>SM_CXSCREEN</c> 在 DPI 感知进程里会随缩放变化，
    /// 而窗口矩形恒为物理像素，混用会让覆盖率算错。
    /// </summary>
    private static (int Width, int Height) GetPhysicalScreenSize()
    {
        // 首选：GetSystemMetricsForDpi 传当前窗口站的 DPI，返回真实物理像素。
        try
        {
            var hdc = GetDC(IntPtr.Zero);
            if (hdc != IntPtr.Zero)
            {
                var dpi = GetDeviceCaps(hdc, LOGPIXELSX);
                ReleaseDC(IntPtr.Zero, hdc);

                if (dpi > 0)
                {
                    var w = GetSystemMetricsForDpi(SM_CXSCREEN, (uint)dpi);
                    var h = GetSystemMetricsForDpi(SM_CYSCREEN, (uint)dpi);
                    if (w > 0 && h > 0) return (w, h);
                }
            }
        }
        catch
        {
            // 老系统没有 GetSystemMetricsForDpi，落到下面的退路
        }

        // 退路：SM_CXSCREEN。在非 DPI 感知或 100% 缩放下它就是物理像素。
        return (GetSystemMetrics(SM_CXSCREEN), GetSystemMetrics(SM_CYSCREEN));
    }

    /// <summary>
    /// 取窗口**可见**边界。优先 <c>DWMWA_EXTENDED_FRAME_BOUNDS</c>（不含 Win10 的窗口阴影），
    /// 拿不到再退回 <c>GetWindowRect</c>。
    ///
    /// 为什么不用 GetWindowRect：它把阴影算进去，黄框会比实际窗口大一圈、看着悬空。
    /// 这一点 QQ 也是同样处理（它导入 DwmGetWindowAttribute）。
    /// </summary>
    private static bool TryGetVisibleBounds(IntPtr hwnd, out RECT rect)
    {
        rect = default;

        const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        var hr = DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var dwmRect,
            Marshal.SizeOf<RECT>());

        if (hr == 0 && dwmRect.Right > dwmRect.Left && dwmRect.Bottom > dwmRect.Top)
        {
            rect = dwmRect;
            return true;
        }

        if (!GetWindowRect(hwnd, out rect)) return false;
        return rect.Right > rect.Left && rect.Bottom > rect.Top;
    }

    private static string GetClassNameString(IntPtr hwnd)
    {
        var sb = new StringBuilder(256);
        return GetClassName(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    private static string GetWindowTextString(IntPtr hwnd)
    {
        var sb = new StringBuilder(512);
        return GetWindowText(hwnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
    }

    // ---------------- 原生互操作 ----------------

    private const int GA_ROOT = 2;
    private const int SM_CXSCREEN = 0;
    private const int SM_CYSCREEN = 1;

    /// <summary>GetDeviceCaps 的 LOGPIXELSX：取某设备上下文的每英寸像素数。</summary>
    private const int LOGPIXELSX = 88;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(POINT point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hwnd, StringBuilder buffer, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hwnd, StringBuilder buffer, int capacity);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    /// <summary>按指定 DPI 取系统度量（返回物理像素）。Win10 1607+。</summary>
    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern int GetDeviceCaps(IntPtr hdc, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(
        IntPtr hwnd, int attribute, out RECT value, int size);
}

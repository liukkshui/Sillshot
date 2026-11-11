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

    /// <summary>
    /// 命中面积超过整屏这个比例就当没命中。
    ///
    /// **v0.5.1 从 0.8 放宽到 0.99**：原来 80% 的阈值把「最大化的正常窗口」
    /// （1920x1080 屏幕上一个最大化的记事本 = 1920x1020 ≈ 94%）全判成"整屏"，
    /// 结果用户把窗口最大化就再也嗅探不到了。真正的整屏窗口是 100%，
    /// 而且桌面/任务栏已经由类名单独排除，这个阈值只需兜住"真·整屏"。
    /// </summary>
    private const double MaxScreenCoverage = 0.99;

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

            // ⚠ 关键：截图遮罩层自己是全屏窗口，WindowFromPoint 必然先命中它。
            // v0.5.0 及以前这里直接 return null，结果是「自动嗅探永远不工作」——
            // 日志里全是「命中自身进程」。正确做法是**穿透自己的窗口**，
            // 继续往下找真正在下面的那个窗口（用户想要的是遮罩下面的那个）。
            //
            // 穿透方式：从命中点开始，按 Z 序逐个往下试（GetWindow(GW_HWNDNEXT)），
            // 跳过我方进程的所有窗口，取第一个不是自己的。
            if (pid == (uint)selfProcessId)
            {
                var beneath = FindWindowBeneath(point, (uint)selfProcessId);
                if (beneath == IntPtr.Zero)
                {
                    LastRejectReason = "命中自身进程（遮罩层），下方没有其它窗口";
                    return null;
                }

                root = beneath;
                GetWindowThreadProcessId(root, out pid);

                if (pid == (uint)selfProcessId)
                {
                    LastRejectReason = "穿透后仍是自身进程";
                    return null;
                }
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
    /// 从 (<paramref name="point"/>) 命中处开始，按 Z 序**向下**找第一个不属于
    /// <paramref name="selfProcessId"/> 的顶层窗口。
    ///
    /// 用途：截图遮罩层自己覆盖整屏，<c>WindowFromPoint</c> 永远先命中它。
    /// 不穿透的话自动嗅探就是死功能（v0.5.0 实测：日志里全是「命中自身进程」）。
    ///
    /// 实现：<c>GetTopWindow</c> 拿到 Z 序最顶，再 <c>GetWindow(GW_HWNDNEXT)</c> 逐个往下；
    /// 对每个候选先判可见、再用 <c>GetWindowRect</c> 做点在矩形内的粗筛，
    /// 最后用 <c>GetWindowThreadProcessId</c> 排除我方进程。
    ///
    /// 为什么不用 <c>ChildWindowFromPointEx(CWP_SKIPINVISIBLE)</c>：那个只在**指定父窗口的
    /// 直接子窗口**里找，跨窗口无法穿透；而遮罩层是桌面的顶层子窗口，必须走 Z 序枚举。
    /// </summary>
    /// <returns>找到的窗口句柄；没有则 <see cref="IntPtr.Zero"/>。</returns>
    private static IntPtr FindWindowBeneath(POINT point, uint selfProcessId)
    {
        var hwnd = GetTopWindow(IntPtr.Zero);

        // 防御性上限：Z 序里可能有几百个窗口，但不会上万。超了就放弃，别死循环。
        for (var guard = 0; hwnd != IntPtr.Zero && guard < 4096; guard++)
        {
            hwnd = GetWindow(hwnd, GW_HWNDNEXT);
            if (hwnd == IntPtr.Zero) break;

            if (!IsWindowVisible(hwnd)) continue;

            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == selfProcessId) continue;

            // 点在窗口矩形内才算（Z 序里的窗口大小不一，必须做这个筛选）
            if (!TryGetVisibleBounds(hwnd, out var rect)) continue;

            if (point.X < rect.Left || point.X >= rect.Right) continue;
            if (point.Y < rect.Top || point.Y >= rect.Bottom) continue;

            // 上溯到根：命中的可能是子窗口，我们要它的顶层
            var root = GetAncestor(hwnd, GA_ROOT);
            if (root == IntPtr.Zero) root = hwnd;

            GetWindowThreadProcessId(root, out var rootPid);
            if (rootPid == selfProcessId) continue;

            return root;
        }

        return IntPtr.Zero;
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
    /// ⚠ 这里踩过两个坑，都记录一下，别再走回去：
    ///
    /// **坑 1：<c>GetSystemMetrics(SM_CXSCREEN)</c>** —— 返回逻辑像素。
    /// 125% 缩放下 1920 的屏报 1536。而窗口矩形（DWM / GetWindowRect）恒为物理像素，
    /// 两者相比会把覆盖率算高，正常窗口被误判成"整屏"。
    ///
    /// **坑 2：<c>GetSystemMetricsForDpi(SM_CXSCREEN, dpi)</c>** —— 看着对，实际不行。
    /// 如果 dpi 传的是 <c>GetDeviceCaps(LOGPIXELSX)</c> 在**未完全 DPI 感知**的上下文里
    /// 拿到的 96，返回的仍是逻辑尺寸（实测 1536x864），覆盖率算出 147%、照样拦。
    ///
    /// **正解：<c>GetDeviceCaps(DESKTOPHORZRES/DESKTOPVERTRES)</c>** —— 这是物理分辨率，
    /// 与窗口矩形同一坐标系，不受 DPI 感知级别影响。实测在 125% 的机器上返回 1920x1080。
    /// 拿不到再退回 <c>EnumDisplaySettings</c> 的 dmPelsWidth/dmPelsHeight（也是物理值）。
    /// </summary>
    private static (int Width, int Height) GetPhysicalScreenSize()
    {
        IntPtr hdc = IntPtr.Zero;
        try
        {
            hdc = GetDC(IntPtr.Zero);
            if (hdc != IntPtr.Zero)
            {
                var w = GetDeviceCaps(hdc, DESKTOPHORZRES);
                var h = GetDeviceCaps(hdc, DESKTOPVERTRES);
                if (w > 0 && h > 0) return (w, h);
            }
        }
        catch
        {
            // 落到下面的退路
        }
        finally
        {
            if (hdc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, hdc);
        }

        // 退路：EnumDisplaySettings 的 dmPelsWidth/Height（同样是物理像素）
        try
        {
            var mode = new DEVMODE();
            mode.dmSize = (short)Marshal.SizeOf<DEVMODE>();
            if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref mode))
            {
                if (mode.dmPelsWidth > 0 && mode.dmPelsHeight > 0)
                    return (mode.dmPelsWidth, mode.dmPelsHeight);
            }
        }
        catch
        {
            // 最后退回逻辑值：至少不会崩
        }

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

    /// <summary>GetWindow 的 GW_HWNDNEXT：Z 序里的下一个（更靠下）窗口。</summary>
    private const uint GW_HWNDNEXT = 2;

    /// <summary>GetDeviceCaps 的 LOGPIXELSX：每英寸像素数（DPI）。</summary>
    private const int LOGPIXELSX = 88;

    /// <summary>GetDeviceCaps 的 DESKTOPHORZRES：桌面物理宽度。</summary>
    private const int DESKTOPHORZRES = 118;

    /// <summary>GetDeviceCaps 的 DESKTOPVERTRES：桌面物理高度。</summary>
    private const int DESKTOPVERTRES = 117;

    /// <summary>EnumDisplaySettings 的当前设置。</summary>
    private const int ENUM_CURRENT_SETTINGS = -1;

    /// <summary>DEVMODE 里我们只关心分辨率；其余字段用定长填充保证布局正确。</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
        public int dmICMMethod;
        public int dmICMIntent;
        public int dmMediaType;
        public int dmDitherType;
        public int dmReserved1;
        public int dmReserved2;
        public int dmPanningWidth;
        public int dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);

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
    private static extern IntPtr GetTopWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr hwnd, uint command);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hwnd);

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

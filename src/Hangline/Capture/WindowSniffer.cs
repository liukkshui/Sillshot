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
    /// 子窗口下钻的最大层数（v0.5.2）。
    ///
    /// 典型窗口树：顶层 → 容器 → 面板 → 控件，3~5 层就到底了。
    /// 给到 8 是防御性的：某些宿主（浏览器、Electron）会嵌套很多层包装窗口，
    /// 但再深也不会有意义；同时这个上限保证异常窗口树不会让枚举死循环。
    /// </summary>
    private const int MaxDescendDepth = 8;

    /// <summary>
    /// 命中面积超过整屏这个比例就当没命中。
    ///
    /// **v0.5.1 从 0.8 放宽到 0.99**：原来 80% 的阈值把「最大化的正常窗口」
    /// （1920x1080 屏幕上一个最大化的记事本 = 1920x1020 ≈ 94%）全判成"整屏"，
    /// 结果用户把窗口最大化就再也嗅探不到了。真正的整屏窗口是 100%，
    /// 而且桌面/任务栏已经由类名单独排除，这个阈值只需兜住"真·整屏"。
    /// </summary>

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

            // 任务栏：不是可框选目标（一条窄带，框它没意义）
            if (IsTaskbar(className))
            {
                LastRejectReason = $"任务栏 ({className})";
                return null;
            }

            // 桌面（Progman / WorkerW / SysListView32）：**v0.5.4 起不再返回 null**。
            //
            // 用户需求：光标放在桌面空白处时，应该框**整个屏幕**（QQ 就是这样）。
            // 之前这里直接拒绝，导致桌面上悬停时完全没有框。
            //
            // 现在返回主显示器的整屏矩形。注意用**物理像素**的屏幕尺寸
            // （GetPhysicalScreenSize），与覆盖层的坐标系一致。
            if (IsDesktop(className))
            {
                var (screenW, screenH) = GetPhysicalScreenSize();
                if (screenW <= 0 || screenH <= 0)
                {
                    LastRejectReason = "桌面：取屏幕尺寸失败";
                    return null;
                }

                LastRejectReason = null;
                Log.Debug($"嗅探：光标在桌面（{className}），框整个屏幕 {screenW}x{screenH}");
                return new SniffedRegion(
                    0, 0, screenW, screenH,
                    (int)pid,
                    "desktop:" + className,
                    "整个屏幕");
            }

            // v0.5.3 逐层下钻（对齐 QQ 的三档粒度）：
            //   1. 光标在窗口**边缘带**内（标题栏 / 边框附近）→ 不钻，直接框整个窗口。
            //      这就是 QQ 里「鼠标放到窗口最上面就能框整个软件」的手感。
            //   2. 否则往下找最深的、包含光标的、尺寸可用的子窗口（框到局部，如资源管理器
            //      的左侧树 / 右侧文件区）。
            //   3. 钻不下去（Qt/自绘窗口没有任何子窗口，如微信）→ 保持顶层窗口。
            //
            // 注意**不要**按「覆盖整屏」拒绝：QQ 在全屏/最大化的窗口上同样能框选。
            // 桌面与任务栏已由 IsDesktopOrShell 单独排除，不需要再用面积兜底。
            var edgeBand = GetEdgeBand(root);
            var rootBounds = GetBoundsOr(root, default);
            var preferWholeWindow = IsInEdgeBand(rootBounds, point, edgeBand);

            // 记住「顶层窗口」句柄：后面裁剪子窗口矩形时以它为界。
            // 下钻会把 root 改成子窗口，所以必须在下钻前存下来。
            var topRoot = root;

            if (!preferWholeWindow)
            {
                var descended = DescendToDeepestChild(root, point, (uint)selfProcessId);
                if (descended != IntPtr.Zero)
                {
                    root = descended;
                    className = GetClassNameString(root);
                    title = GetWindowTextString(root);
                    LastClassName = className;
                }
            }
            else
            {
                LastRejectReason = null;
                Log.Debug($"嗅探：光标在窗口边缘带内（{edgeBand}px），框整个窗口 {className}");
            }

            if (!TryGetVisibleBounds(root, out var rect))
            {
                LastRejectReason = "取窗口边界失败";
                return null;
            }

            // ⚠ v0.5.3 修复：子窗口矩形必须**裁剪进顶层窗口的可见范围**。
            //
            // 实测问题（截图可见）：资源管理器里悬停到文件列表时，探到的
            // DirectUIHWND 报 717x426，比窗口本身还宽——框伸到桌面上没有软件的空白处去了。
            // 原因是 Win32 里子窗口的 GetWindowRect 报的是它**自己的**矩形，
            // 而某些 DirectUI / 自绘容器会报一个比父窗口更大的"逻辑内容区"
            // （它们在内部用滚动/虚拟化布局，内容可以比可视区大）。
            //
            // 用户看到的是"框到了一个根本没东西的地方"，这比不框更糟。
            // 所以一律取子窗口矩形与顶层窗口矩形的**交集**。
            // 交集为空说明子窗口完全在窗口外（已滚出可视区、或报了个离谱值），
            // 退回顶层窗口的整框。
            var topBounds = GetBoundsOr(topRoot, default);
            if (topBounds.Right > topBounds.Left && topBounds.Bottom > topBounds.Top)
            {
                var clamped = Intersect(rect, topBounds);
                if (clamped.Right > clamped.Left && clamped.Bottom > clamped.Top)
                {
                    if (clamped.Left != rect.Left || clamped.Top != rect.Top ||
                        clamped.Right != rect.Right || clamped.Bottom != rect.Bottom)
                    {
                        Log.Debug($"嗅探：子窗口矩形 {rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top} " +
                                  $"超出顶层窗口，已裁剪为 {clamped.Left},{clamped.Top} {clamped.Right - clamped.Left}x{clamped.Bottom - clamped.Top}");
                    }
                    rect = clamped;
                }
                else
                {
                    Log.Debug($"嗅探：子窗口完全落在顶层窗口外，退回顶层窗口整框");
                    rect = topBounds;
                    className = GetClassNameString(topRoot);
                    title = GetWindowTextString(topRoot);
                    LastClassName = className;
                }
            }

            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;

            if (w < MinSizePx || h < MinSizePx)
            {
                LastRejectReason = $"区域太小 {w}x{h}";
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
    /// 两个矩形的交集。无交集时返回一个宽或高 &lt;= 0 的退化矩形（调用方据此判断）。
    ///
    /// 用途：把子窗口矩形裁进顶层窗口的可见范围。
    /// 某些 DirectUI / 自绘容器会把子窗口报成比父窗口更大（内部虚拟滚动的内容区），
    /// 不裁剪的话框会伸到窗口外的桌面空白处。
    /// </summary>
    private static RECT Intersect(RECT a, RECT b)
    {
        return new RECT
        {
            Left = Math.Max(a.Left, b.Left),
            Top = Math.Max(a.Top, b.Top),
            Right = Math.Min(a.Right, b.Right),
            Bottom = Math.Min(a.Bottom, b.Bottom),
        };
    }

    /// <summary>
    /// 取窗口的「边缘带」宽度（物理像素）。
    ///
    /// 光标落在距窗口边界这么近的范围内时，判定用户想框**整个窗口**而不下钻。
    /// 取 32px：足够覆盖标题栏高度（Win11 约 32px）与常见边框，
    /// 又不会把窗口内容区上部误算进去。
    /// </summary>
    private const int EdgeBandPx = 32;

    /// <summary>
    /// 取该窗口的边缘带宽度。固定 <see cref="EdgeBandPx"/>，做成方法是为了
    /// 将来要按 DPI 或窗口类型调整时只改一处。
    /// </summary>
    private static int GetEdgeBand(IntPtr hwnd) => EdgeBandPx;

    /// <summary>
    /// 点是否落在窗口的**边缘带**内（距四边都小于 <paramref name="band"/>）。
    ///
    /// 这是 QQ「鼠标放到窗口最上面就能框整个软件」的判定：
    /// 光标贴着标题栏/边框时，用户要的是整个窗口，不是里面某个控件。
    /// 不下钻就不会钻到 32px 高的标题栏子窗口上。
    /// </summary>
    private static bool IsInEdgeBand(RECT rect, POINT point, int band)
    {
        if (rect.Right <= rect.Left || rect.Bottom <= rect.Top) return false;
        if (band <= 0) return false;

        // 上 / 下 / 左 / 右任一侧进入边缘带即算
        if (point.Y - rect.Top < band) return true;
        if (rect.Bottom - point.Y < band) return true;
        if (point.X - rect.Left < band) return true;
        if (rect.Right - point.X < band) return true;

        return false;
    }

    /// <summary>
    /// 从 <paramref name="root"/> 往下逐层找**最深的、包含该点、尺寸仍可用**的子窗口。
    ///
    /// 这是 QQ 截图手感的关键一层：只框顶层窗口时，光标悬停在记事本里框住的是整个记事本；
    /// 逐层下钻后能框到编辑器正文区、某个按钮、某个面板。
    ///
    /// 算法：每层用 <c>EnumChildWindows</c> 遍历直接子窗口，
    /// 找第一个「可见 + 包含该点 + 尺寸 >= MinSizePx」的，然后进到它里面再找一层。
    /// 一直走到没有更深的候选为止。
    ///
    /// 三条防呆（都是从"框错比不框更糟"出发的）：
    /// 1. **必须有界**：最多下钻 <see cref="MaxDescendDepth"/> 层，防止异常窗口树死循环；
    /// 2. **尺寸不能变小到不可用**：子窗口小于 <see cref="MinSizePx"/> 就不下钻，
    ///    否则会框到 1px 的分隔条上；
    /// 3. **面积不能反而变大**：子窗口若比父窗口还大（某些自绘宿主会这样报），
    ///    采信它等于把框放大，宁可不钻。
    /// </summary>
    /// <returns>最深的可用子窗口；没有则 <see cref="IntPtr.Zero"/>。</returns>
    private static IntPtr DescendToDeepestChild(IntPtr root, POINT point, uint selfProcessId)
    {
        var current = root;
        if (!TryGetVisibleBounds(current, out var currentRect)) return IntPtr.Zero;

        for (var depth = 0; depth < MaxDescendDepth; depth++)
        {
            var next = FindContainingChild(current, point, selfProcessId, currentRect);
            if (next == IntPtr.Zero) break;

            current = next;
            currentRect = GetBoundsOr(next, currentRect);
        }

        // 一层都没钻下去就返回 Zero（调用方据此保留原 root）
        return current == root ? IntPtr.Zero : current;
    }

    /// <summary>
    /// 在 <paramref name="parent"/> 的**直接子窗口**里找第一个满足条件的。
    /// 条件：可见、属于别的进程、包含该点、尺寸 >= MinSizePx、且不比父窗口大。
    /// </summary>
    private static IntPtr FindContainingChild(
        IntPtr parent, POINT point, uint selfProcessId, RECT parentRect)
    {
        var found = IntPtr.Zero;
        var parentArea = (long)(parentRect.Right - parentRect.Left) * (parentRect.Bottom - parentRect.Top);

        // EnumChildWindows 的回调里不能直接 return，用一个闭包变量记结果。
        // 注意：回调返回 false 会**终止枚举**，这里用 true + 提前记录来"停下"。
        EnumChildProc callback = (child, _) =>
        {
            if (found != IntPtr.Zero) return false;   // 已找到，停止枚举

            if (!IsWindowVisible(child)) return true;

            GetWindowThreadProcessId(child, out var pid);
            if (pid == selfProcessId) return true;

            if (!TryGetVisibleBounds(child, out var r)) return true;

            // 必须包含光标
            if (point.X < r.Left || point.X >= r.Right) return true;
            if (point.Y < r.Top || point.Y >= r.Bottom) return true;

            var w = r.Right - r.Left;
            var h = r.Bottom - r.Top;
            if (w < MinSizePx || h < MinSizePx) return true;

            // 子窗口不能比父窗口大（某些自绘宿主会把子窗口报成整屏）
            var area = (long)w * h;
            if (parentArea > 0 && area > parentArea) return true;

            found = child;
            return false;
        };

        try
        {
            EnumChildWindows(parent, callback, IntPtr.Zero);
        }
        catch
        {
            // 枚举失败就当没有子窗口，退回父窗口
        }

        return found;
    }

    /// <summary>取窗口边界；拿不到就沿用调用方给的兜底值。</summary>
    private static RECT GetBoundsOr(IntPtr hwnd, RECT fallback)
        => TryGetVisibleBounds(hwnd, out var r) ? r : fallback;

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
    /// 是否是「桌面」窗口（Progman / WorkerW / SysListView32）。
    ///
    /// v0.5.4 起桌面**不再被拒绝**：光标在桌面空白处时框整个屏幕（对齐 QQ）。
    /// 这个方法只用于识别，判定结果由调用方决定怎么用。
    /// </summary>
    private static bool IsDesktop(string className) => className switch
    {
        "Progman" => true,
        "WorkerW" => true,
        "SysListView32" => true,
        _ => false,
    };

    /// <summary>
    /// 是否是任务栏（一条窄边，不是有意义的框选目标）。
    /// </summary>
    private static bool IsTaskbar(string className) => className switch
    {
        "Shell_TrayWnd" => true,
        "Shell_SecondaryTrayWnd" => true,
        _ => false,
    };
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

        // 路径 1：DWM 扩展边框（物理像素，且不含阴影）。顶层窗口走这条。
        const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
        var hr = DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var dwmRect,
            Marshal.SizeOf<RECT>());

        if (hr == 0 && dwmRect.Right > dwmRect.Left && dwmRect.Bottom > dwmRect.Top)
        {
            rect = dwmRect;
            return true;
        }

        // 路径 2：GetWindowRect + DPI 换算。
        // 子窗口（如 Chromium 的 Chrome_RenderWidgetHostHWND）DWM 不管，路径 1 会失败；
        // 而 GetWindowRect 对子窗口可能返回**逻辑像素**，必须换算回物理像素，
        // 否则框会小一圈、位置偏（125% 机器上肉眼可见）。
        if (!GetWindowRect(hwnd, out var raw)) return false;
        if (raw.Right <= raw.Left || raw.Bottom <= raw.Top) return false;

        rect = ScaleRectToPhysical(hwnd, raw);
        return rect.Right > rect.Left && rect.Bottom > rect.Top;
    }

    /// <summary>
    /// 把 GetWindowRect 的结果换算成物理像素。
    ///
    /// 用该窗口所在显示器的实际缩放比（GetDpiForWindow / 96）。
    /// 比值为 1（100% 缩放）时原样返回——最常见也最安全的情况，不做任何改动。
    /// </summary>
    private static RECT ScaleRectToPhysical(IntPtr hwnd, RECT rect)
    {
        try
        {
            var scale = GetWindowDpiScale(hwnd);
            if (!(scale > 1.0)) return rect;

            return new RECT
            {
                Left = (int)Math.Round(rect.Left * scale),
                Top = (int)Math.Round(rect.Top * scale),
                Right = (int)Math.Round(rect.Right * scale),
                Bottom = (int)Math.Round(rect.Bottom * scale),
            };
        }
        catch
        {
            // 换算失败用原值：宁可坐标可能偏，也不能因为换算把嗅探整个干掉
            return rect;
        }
    }

    /// <summary>
    /// 取窗口所在显示器的 DPI 缩放比（1.0 = 100%，1.25 = 125%）。
    /// 优先 GetDpiForWindow；拿不到用物理屏宽 / 逻辑屏宽推算；都不行返回 1.0。
    /// </summary>
    private static double GetWindowDpiScale(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi > 0) return dpi / 96.0;
        }
        catch
        {
            // 老系统没有 GetDpiForWindow
        }

        var (physW, _) = GetPhysicalScreenSize();
        var logicalW = GetSystemMetrics(SM_CXSCREEN);
        if (physW > 0 && logicalW > 0 && physW != logicalW)
        {
            return (double)physW / logicalW;
        }

        return 1.0;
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

    /// <summary>EnumChildWindows 的回调签名。</summary>
    private delegate bool EnumChildProc(IntPtr hwnd, IntPtr lParam);

    /// <summary>遍历某窗口的**直接子窗口**（不递归）。返回 false 终止枚举。</summary>
    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr parent, EnumChildProc callback, IntPtr lParam);

    /// <summary>取窗口的 DPI（Win10 1607+）。96 = 100%，120 = 125%。</summary>
    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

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

namespace Sillshot.Capture;

using System.Windows.Automation;
using Sillshot.Core;
using Sillshot.Diagnostics;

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
/// 窗口/控件自动嗅探（v0.4.1，做法参考 Snow Shot 的 snow-ui-selector）。
///
/// 为什么用 UI Automation 而不是 WindowFromPoint：
/// WindowFromPoint 只能拿到**顶层窗口**（浏览器还会返回内部的渲染子窗口），
/// 而 UIA 能精确到**控件级**——实测在记事本上能拿到 <c>Document</c>（文本编辑区），
/// 而不是整个窗口。这对"自动识别框选区域"是决定性的。
///
/// 实现要点（都是实测踩出来的）：
/// - 用托管 <c>UIAutomationClient</c>，**不要手写 COM vtable**（会返回 E_POINTER 并崩溃）。
/// - 读 <c>elem.Current.*</c> 可能抛异常，必须整体包在 try/catch 里，取不到就返回 null。
/// - <c>FromPoint</c> 的坐标是**物理像素**，调用方负责传对。
/// - 排除自身进程，免得框到自己。
///
/// 线程约束：UIA 的客户端对象是 apartment-bound 的，应在同一个 UI 线程上调用
/// （本项目的覆盖层就是在 UI 线程的鼠标移动里调它的）。
/// </summary>
public static class WindowSniffer
{
    /// <summary>可采纳区域的最小边长（物理像素）。</summary>
    private const int MinSizePx = 24;

    /// <summary>
    /// 嗅探 (<paramref name="x"/>, <paramref name="y"/>) 处的控件区域。
    /// 取不到、太小、或属于自身进程时返回 null。**任何异常都在内部吞掉。**
    /// </summary>
    /// <param name="x">光标 X（物理像素，屏幕绝对坐标）。</param>
    /// <param name="y">光标 Y（物理像素，屏幕绝对坐标）。</param>
    /// <param name="selfProcessId">本进程 pid，用于排除嗅到自己。</param>
    public static SniffedRegion? Probe(int x, int y, int selfProcessId)
    {
        try
        {
            var elem = AutomationElement.FromPoint(new System.Windows.Point(x, y));
            if (elem is null) return null;

            var cur = elem.Current;
            if (cur.ProcessId == selfProcessId) return null;

            var rect = cur.BoundingRectangle;
            if (rect.Width < MinSizePx || rect.Height < MinSizePx)
            {
                return null;
            }

            var typeName = cur.ControlType?.ProgrammaticName ?? "";
            if (!WindowPickPolicy.IsAdoptableControlType(typeName)) return null;

            return new SniffedRegion(
                (int)Math.Round(rect.X),
                (int)Math.Round(rect.Y),
                (int)Math.Round(rect.Width),
                (int)Math.Round(rect.Height),
                cur.ProcessId,
                typeName,
                cur.Name ?? "");
        }
        catch (Exception ex)
        {
            // 有的元素读属性必抛（实测），不能让它冒泡到覆盖层的鼠标处理里。
            Log.Debug($"嗅探控件失败: {ex.GetType().Name}");
            return null;
        }
    }
}

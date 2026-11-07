namespace Hangline.ScrollCapture;

using System.Runtime.InteropServices;
using Hangline.Diagnostics;
using Hangline.Interop;

/// <summary>
/// 自动滚动用的滚轮注入器（v0.4.0）。
///
/// SendInput 的滚轮消息投给**光标下的窗口**，所以必须先把光标移到选区内、
/// 且选区下的窗口是前台窗口 —— 见 <see cref="PrepareForeground"/>。
/// </summary>
public static class ScrollInjector
{
    /// <summary>
    /// 一次性注入 <paramref name="notches"/> 格滚轮。
    /// 正数向上滚，负数向下滚；0 直接返回。
    ///
    /// 一次 SendInput 发多个 delta 比循环调用更接近真实滚轮（系统会合并处理）。
    /// </summary>
    public static void SendWheel(int notches)
    {
        if (notches == 0) return;

        var count = Math.Abs(notches);
        var dir = notches > 0 ? NativeMethods.WHEEL_DELTA : -NativeMethods.WHEEL_DELTA;

        var inputs = new NativeMethods.INPUT[count];
        for (var i = 0; i < count; i++)
        {
            inputs[i].type = NativeMethods.INPUT_MOUSE;
            inputs[i].mi.dwFlags = NativeMethods.MOUSEEVENTF_WHEEL;
            inputs[i].mi.mouseData = (uint)dir;
        }

        var size = Marshal.SizeOf<NativeMethods.INPUT>();
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, size);
        if (sent != inputs.Length)
        {
            var err = Marshal.GetLastWin32Error();
            Log.Error($"SendInput 滚轮失败：发送 {sent}/{inputs.Length}，错误码 {err}，INPUT 大小 {size}");
            throw new InvalidOperationException(
                $"SendInput 失败（Win32 {err}，INPUT 大小 {size} 字节）");
        }
    }

    /// <summary>
    /// 把光标移到 (<paramref name="px"/>, <paramref name="py"/>) 并尝试让它下面的窗口成为前台。
    /// 返回 false 表示前端锁定等原因无法接手，调用方应**降级回手动模式**而不是强行注入。
    /// </summary>
    public static bool PrepareForeground(int px, int py)
    {
        try
        {
            NativeMethods.SetCursorPos(px, py);

            var pt = new NativeMethods.POINT { X = px, Y = py };
            var target = NativeMethods.WindowFromPoint(pt);
            if (target == IntPtr.Zero)
            {
                Log.Info("自动滚动：光标下没有窗口");
                return false;
            }

            // 上溯到顶层窗口再判前台。
            var root = NativeMethods.GetAncestor(target, NativeMethods.GA_ROOT);
            if (root == IntPtr.Zero) root = target;

            if (NativeMethods.GetForegroundWindow() == root) return true;

            if (NativeMethods.SetForegroundWindow(root))
            {
                Log.Info("自动滚动：已把目标窗口提到前台");
                return true;
            }

            Log.Info("自动滚动：无法把目标窗口提到前台（前端锁定）");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("自动滚动：准备前台窗口失败", ex);
            return false;
        }
    }
}

/// <summary>
/// 光标接管：把光标移到某处并隐藏，<see cref="Dispose"/> 时还原。
///
/// <b>必须</b>用 using 或 try/finally 包住滚动循环——否则中途抛异常会让光标永久隐藏。
/// <c>ShowCursor</c> 是引用计数，hide/show 必须成对。
/// </summary>
public sealed class CursorTakeover : IDisposable
{
    private readonly int _savedX;
    private readonly int _savedY;
    private bool _hidden;
    private bool _disposed;

    private CursorTakeover(int savedX, int savedY, int targetX, int targetY)
    {
        _savedX = savedX;
        _savedY = savedY;

        // 先隐藏再定位：若定位失败，隐藏已经生效，Dispose 会把它还原。
        NativeMethods.ShowCursor(false);
        _hidden = true;

        if (!NativeMethods.SetCursorPos(targetX, targetY))
        {
            var err = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
            Dispose();   // 回滚：恢复光标显示与位置
            throw new InvalidOperationException($"SetCursorPos 失败（Win32 {err}）");
        }
    }

    /// <summary>
    /// 接管光标到指定屏幕坐标并隐藏。返回的对象 Dispose 后恢复。
    /// </summary>
    public static CursorTakeover Take(int targetX, int targetY)
    {
        if (!NativeMethods.GetCursorPos(out var saved))
            throw new InvalidOperationException("GetCursorPos 失败");

        return new CursorTakeover(saved.X, saved.Y, targetX, targetY);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hidden)
        {
            NativeMethods.ShowCursor(true);
            _hidden = false;
        }

        NativeMethods.SetCursorPos(_savedX, _savedY);
    }
}

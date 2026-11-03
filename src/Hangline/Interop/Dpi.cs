using Hangline.Diagnostics;

namespace Hangline.Interop;

/// <summary>
/// 物理像素 → DIP 的缩放比例（dpi / 96）。
///
/// 冻结帧是物理像素，WPF 窗口 Left/Top/Width/Height 与鼠标坐标是 DIP；两者之间必须显式换算，
/// 否则 125% 缩放下覆盖层会大 1.25 倍并整体错位（本机 1920x1080 物理 / 1536x864 DIP）。
///
/// 单屏假设：只返回一个比例（虚拟屏中心所在显示器）。混合 DPI 多屏没法用一个覆盖层
/// 同时对齐两套比例，Task 11 的按屏覆盖层取代它。
/// </summary>
internal static class Dpi
{
    private static bool _fallbackLogged;

    public static double ScaleAt(int px, int py)
    {
        try
        {
            var monitor = NativeMethods.MonitorFromPoint(
                new NativeMethods.POINT { X = px, Y = py }, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (monitor == IntPtr.Zero) return Fallback("MonitorFromPoint 返回 0");

            var hr = NativeMethods.GetDpiForMonitor(
                monitor, NativeMethods.MDT_EFFECTIVE_DPI, out var dpiX, out _);
            if (hr != 0 || dpiX == 0) return Fallback($"GetDpiForMonitor hr=0x{hr:X8} dpiX={dpiX}");

            return dpiX / 96.0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return Fallback(ex.GetType().Name);
        }
    }

    /// <summary>查询失败按 100% 处理；只记一次，避免每次截图刷日志。</summary>
    private static double Fallback(string reason)
    {
        if (!_fallbackLogged)
        {
            _fallbackLogged = true;
            Log.Debug($"DPI 查询失败（{reason}），按 100% 处理");
        }
        return 1.0;
    }
}

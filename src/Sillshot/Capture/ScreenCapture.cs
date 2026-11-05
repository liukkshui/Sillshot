using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Capture;

public static class ScreenCapture
{
    // 单帧原始像素上限（BGRA 4 字节/像素）：约 3 块 4K（3840x2160x4 ≈ 31.6MB）的空间，
    // 超过说明虚拟桌面异常巨大（8K 多屏拼接），超出的分配只会把 UI 线程拖进 OOM，直接拒绝。
    private const long MaxFrameBytes = 160L * 1024 * 1024;

    /// <summary>
    /// 一次性抓下整个虚拟屏（所有显示器），返回冻结后的位图与虚拟屏左上角坐标。
    /// 冻结帧：调用方之后再叠加遮罩也不会丢掉右键菜单/工具提示这类一移动就消失的内容。
    /// </summary>
    public static (BitmapSource Image, int X, int Y) CaptureVirtualScreen()
    {
        var sw = Stopwatch.StartNew();
        var x = NativeMethods.GetSystemMetrics(NativeMethods.SM_XVIRTUALSCREEN);
        var y = NativeMethods.GetSystemMetrics(NativeMethods.SM_YVIRTUALSCREEN);
        var w = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXVIRTUALSCREEN);
        var h = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYVIRTUALSCREEN);
        if (w <= 0 || h <= 0) throw new InvalidOperationException("虚拟屏幕尺寸无效");

        var bytes = (long)w * h * 4;
        if (bytes > MaxFrameBytes)
            throw new InvalidOperationException(
                $"虚拟屏幕 {w}x{h} 超出单帧上限（{bytes / (1024.0 * 1024.0):F0} MB > {MaxFrameBytes / (1024 * 1024)} MB）");

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            throw new InvalidOperationException($"GetDC 失败（Win32 {Marshal.GetLastWin32Error()}）");

        var memDc = IntPtr.Zero;
        var bmp = IntPtr.Zero;
        var old = IntPtr.Zero;
        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                throw new InvalidOperationException($"CreateCompatibleDC 失败（Win32 {Marshal.GetLastWin32Error()}）");

            bmp = NativeMethods.CreateCompatibleBitmap(screenDc, w, h);
            if (bmp == IntPtr.Zero)
                throw new InvalidOperationException(
                    $"CreateCompatibleBitmap {w}x{h} 失败（Win32 {Marshal.GetLastWin32Error()}）");

            old = NativeMethods.SelectObject(memDc, bmp);
            if (old == IntPtr.Zero)
            {
                // 选不进 DC 时 DC 还挂着 1x1 的默认位图，BitBlt 照样返回 TRUE、抓出来是黑的。
                throw new InvalidOperationException($"SelectObject 失败（Win32 {Marshal.GetLastWin32Error()}）");
            }

            if (!NativeMethods.BitBlt(memDc, 0, 0, w, h, screenDc, x, y,
                    NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
                throw new InvalidOperationException($"BitBlt 失败（Win32 {Marshal.GetLastWin32Error()}）");

            // 先摘掉位图再交给 WIC：GetDIBits 不允许对仍被 DC 选中的位图调用。
            NativeMethods.SelectObject(memDc, old);
            old = IntPtr.Zero;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();

            sw.Stop();
            Log.Info($"抓屏 {w}x{h} @ ({x},{y}) 耗时 {sw.Elapsed.TotalMilliseconds:F1}ms");
            return (source, x, y);
        }
        finally
        {
            if (old != IntPtr.Zero) NativeMethods.SelectObject(memDc, old);
            if (bmp != IntPtr.Zero) NativeMethods.DeleteObject(bmp);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    /// <summary>
    /// 抓屏幕上一块矩形（物理像素）。用于采样桌面底色这类小范围读取，
    /// 不冻结、不打日志——调用方自己决定要不要留。
    /// </summary>
    public static BitmapSource CaptureRegion(int x, int y, int width, int height)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), $"区域尺寸无效：{width}x{height}");

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            throw new InvalidOperationException($"GetDC 失败（Win32 {Marshal.GetLastWin32Error()}）");

        var memDc = IntPtr.Zero;
        var bmp = IntPtr.Zero;
        var old = IntPtr.Zero;
        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                throw new InvalidOperationException($"CreateCompatibleDC 失败（Win32 {Marshal.GetLastWin32Error()}）");

            bmp = NativeMethods.CreateCompatibleBitmap(screenDc, width, height);
            if (bmp == IntPtr.Zero)
                throw new InvalidOperationException($"CreateCompatibleBitmap {width}x{height} 失败");

            old = NativeMethods.SelectObject(memDc, bmp);
            if (old == IntPtr.Zero) throw new InvalidOperationException("SelectObject 失败");

            if (!NativeMethods.BitBlt(memDc, 0, 0, width, height, screenDc, x, y,
                    NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
                throw new InvalidOperationException($"BitBlt 失败（Win32 {Marshal.GetLastWin32Error()}）");

            NativeMethods.SelectObject(memDc, old);
            old = IntPtr.Zero;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bmp, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            if (old != IntPtr.Zero) NativeMethods.SelectObject(memDc, old);
            if (bmp != IntPtr.Zero) NativeMethods.DeleteObject(bmp);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

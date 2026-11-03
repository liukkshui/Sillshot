using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Capture;

public static class ScreenCapture
{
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

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) throw new InvalidOperationException("GetDC 失败");

        var memDc = NativeMethods.CreateCompatibleDC(screenDc);
        var bmp = NativeMethods.CreateCompatibleBitmap(screenDc, w, h);
        var old = IntPtr.Zero;
        try
        {
            if (memDc == IntPtr.Zero) throw new InvalidOperationException("CreateCompatibleDC 失败");
            if (bmp == IntPtr.Zero) throw new InvalidOperationException("CreateCompatibleBitmap 失败");

            old = NativeMethods.SelectObject(memDc, bmp);
            if (!NativeMethods.BitBlt(memDc, 0, 0, w, h, screenDc, x, y,
                    NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
                throw new InvalidOperationException("BitBlt 失败");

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
            if (screenDc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hangline.Capture;
using Hangline.Core;
using Hangline.Diagnostics;
using Hangline.Interop;
using Hangline.Screens;

namespace Hangline.Line;

/// <summary>
/// 采样条子将要占据的那条屏幕带，判断桌面底色是深还是浅。
///
/// 只在条子展开之前抓一次：那一刻条子还没显示，抓到的就是"背后真实的桌面"，
/// 不会被自己的绳子/相框污染。抓的是 40 DIP 高的窄条，成本 ~5ms。
/// </summary>
internal static class LightnessProbe
{
    /// <summary>
    /// 采样在条子锚点附近（绳子高度那条带）。返回 true 表示背景偏深、前景该用亮色。
    /// 抓屏失败时回退成"用亮色"——深色壁纸最常见，且亮色在多数背景上都看得见。
    /// </summary>
    public static bool PreferLightForeground(ScreenGeometry geometry)
    {
        try
        {
            var scale = geometry.Scale > 0 ? geometry.Scale : 1.0;

            // 抓条子的中间一段（避开屏幕最左/最右，那里常驻图标和任务栏）。
            var bandTopPx = geometry.Top + (int)Math.Round(RopeVisual.EdgeY * scale);
            var bandHeightPx = (int)Math.Round(24 * scale);
            var insetPx = (int)Math.Round(geometry.Width * 0.2);
            var widthPx = Math.Max(32, geometry.Width - insetPx * 2);

            var frame = ScreenCapture.CaptureRegion(
                geometry.Left + insetPx, bandTopPx, widthPx, Math.Max(8, bandHeightPx));

            var luminance = AverageOf(frame);
            var light = SurfaceContrast.UseLightForeground(luminance);
            Log.Debug($"桌面亮度采样 luma={luminance:0.###} -> foreground={(light ? "白" : "黑")}");
            return light;
        }
        catch (Exception ex)
        {
            Log.Error("桌面亮度采样失败，回退为白绳", ex);
            return true;
        }
    }

    private static double AverageOf(BitmapSource frame)
    {
        // 统一转成 Bgra32，否则索引语义不一致。
        var bgra = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);

        var stride = bgra.PixelWidth * 4;
        var buffer = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(buffer, stride, 0);

        return SurfaceContrast.AverageLuminance(buffer, stride, bgra.PixelWidth, bgra.PixelHeight);
    }
}

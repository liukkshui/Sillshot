namespace Sillshot.Core;

/// <summary>
/// 桌面深浅判定：决定绳子和夹子该画成白还是黑。
///
/// 采样到的是一小块屏幕区域的像素，这里只做纯计算（无 WPF/无 IO），
/// 方便单测。真实采样由 Line/LightnessProbe 负责。
/// </summary>
public static class SurfaceContrast
{
    /// <summary>
    /// 低于这个亮度就用亮色（白绳），高于就用暗色（黑绳）。
    /// 0.5 是感知中点：深色壁纸（<0.5）配白绳对比强，浅色壁纸配黑绳。
    /// </summary>
    public const double Threshold = 0.5;

    /// <summary>相对亮度（Rec. 709 加权）。输入 sRGB 0..255，返回 0..1。</summary>
    public static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Linear(byte v)
        {
            var s = v / 255.0;
            return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linear(r) + 0.7152 * Linear(g) + 0.0722 * Linear(b);
    }

    /// <summary>
    /// 一帧 BGRA32 像素（不含行尾填充）的平均亮度。
    /// 用抽样而不是全量：一块 40 像素高的条带全量也就几万像素，
    /// 但按 16 步长跳着取已经足够稳定，且不受噪点/孤立亮点影响。
    /// </summary>
    public static double AverageLuminance(ReadOnlySpan<byte> bgra, int stride, int width, int height)
    {
        if (width <= 0 || height <= 0 || stride < width * 4) return 0.5;

        const int step = 16;
        var sum = 0.0;
        var count = 0;

        for (var y = 0; y < height; y += step)
        {
            var rowStart = y * stride;
            for (var x = 0; x < width; x += step)
            {
                var i = rowStart + x * 4;
                sum += RelativeLuminance(bgra[i + 2], bgra[i + 1], bgra[i]);
                count++;
            }
        }

        return count == 0 ? 0.5 : sum / count;
    }

    /// <summary>深色背景 → 用亮色前景（白绳白夹子）。</summary>
    public static bool UseLightForeground(double luminance) => luminance < Threshold;
}

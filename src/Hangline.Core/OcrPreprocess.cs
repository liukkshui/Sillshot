namespace Hangline.Core;

/// <summary>
/// OCR 前的图像预处理（v0.5.1）。
///
/// 为什么需要：Windows 内置 OCR 引擎对小字号、低对比度、带背景纹理的截图识别率很差。
/// 实测同一张图，直接喂原图可能只认出零星几个字；放大 2 倍 + 增强对比后再喂，
/// 识别率显著提升。这不是"调参玄学"——OCR 引擎内部按固定窗口做特征提取，
/// 输入分辨率越高，单字占的像素越多，笔画分离得越清楚。
///
/// 本类是**纯逻辑**（操作 BGRA 字节数组），不依赖 WPF，可单测。
/// 调用方负责把 BitmapSource 转成 BGRA 数组、处理后转回来。
/// </summary>
public static class OcrPreprocess
{
    /// <summary>
    /// 小图的放大倍数上限。超过这个倍数的图不再放大（否则内存与耗时都失控）。
    /// 经验值：短边小于 1000px 时放大会明显改善识别，再大就没收益了。
    /// </summary>
    public const double MaxUpscale = 2.0;

    /// <summary>放大后的像素上限（宽×高）。超过就降低倍数，避免 OOM。</summary>
    public const long MaxPixelsAfterUpscale = 16_000_000;

    /// <summary>
    /// 计算该图应该放大多少倍。
    ///
    /// 规则：
    /// - 短边 >= 1000px 不放大（已经够大，放大只是变慢）
    /// - 否则按 <see cref="MaxUpscale"/> 放大，但不超过 <see cref="MaxPixelsAfterUpscale"/>
    /// - 结果不小于 1（永不缩小）
    /// </summary>
    public static double SuggestedScale(int width, int height)
    {
        if (width <= 0 || height <= 0) return 1.0;

        var shortSide = Math.Min(width, height);
        if (shortSide >= 1000) return 1.0;

        // 原图本身已经超过面积上限：无论如何都会超，只能按 1 倍喂（不放大）。
        // 注意这里必须提前返回——否则下面的 sqrt 会算出 <1 的值，被 Max 夹成 1，
        // 看起来"没放大"但调用方可能仍以为面积已达标。
        var originalPixels = (double)width * height;
        if (originalPixels >= MaxPixelsAfterUpscale) return 1.0;

        var scale = MaxUpscale;

        // 按面积上限收敛：w*s*h*s <= MaxPixels → s <= sqrt(MaxPixels/(w*h))
        var maxByArea = Math.Sqrt(MaxPixelsAfterUpscale / originalPixels);
        if (scale > maxByArea) scale = maxByArea;

        return Math.Max(1.0, scale);
    }

    /// <summary>
    /// 增强对比度：把像素值向两端拉开，让文字（深色）与背景（浅色）分得更开。
    ///
    /// 算法：以直方图的 2% / 98% 分位作为黑场与白场，线性拉伸到 0~255。
    /// 用分位数而不是直接看 min/max：截图里常有一两个极值噪点，
    /// 按 min/max 拉伸会让整图几乎不变（对比度没提升）。
    /// </summary>
    /// <param name="bgra">BGRA 像素数组（原地修改）。</param>
    /// <param name="width">宽。</param>
    /// <param name="height">高。</param>
    public static void StretchContrast(byte[] bgra, int width, int height)
    {
        if (bgra is null || width <= 0 || height <= 0) return;
        var pixelCount = width * height;
        if (bgra.Length < pixelCount * 4) return;

        // 灰度直方图（只用绿色通道做代表：Weight 最大、对亮度贡献最高）
        var histogram = new int[256];
        for (var i = 0; i < pixelCount; i++)
        {
            histogram[bgra[i * 4 + 1]]++;
        }

        // 找 2% / 98% 分位
        var lowCount = (int)(pixelCount * 0.02);
        var highCount = (int)(pixelCount * 0.98);

        var low = 0;
        var acc = 0;
        for (var v = 0; v < 256; v++)
        {
            acc += histogram[v];
            if (acc >= lowCount) { low = v; break; }
        }

        var high = 255;
        acc = 0;
        for (var v = 255; v >= 0; v--)
        {
            acc += histogram[v];
            if (acc >= pixelCount - highCount) { high = v; break; }
        }

        // 黑白场太近说明已经是高对比图（或纯色图），拉伸没有意义还会放大噪声
        if (high - low < 24) return;

        var lut = new byte[256];
        var range = high - low;
        for (var v = 0; v < 256; v++)
        {
            var mapped = (v - low) * 255 / range;
            lut[v] = (byte)Math.Clamp(mapped, 0, 255);
        }

        for (var i = 0; i < pixelCount; i++)
        {
            var o = i * 4;
            bgra[o] = lut[bgra[o]];         // B
            bgra[o + 1] = lut[bgra[o + 1]]; // G
            bgra[o + 2] = lut[bgra[o + 2]]; // R
            // A 不动
        }
    }

    /// <summary>
    /// 最近的放大倍数（用于日志与测试断言）。
    /// </summary>
    public static bool ShouldUpscale(int width, int height) => SuggestedScale(width, height) > 1.0;
}

namespace Sillshot.Core.ScrollCapture;

/// <summary>长截图的尺寸校验与上限换算（纯逻辑，可单测）。</summary>
public static class ScrollGeometry
{
    /// <summary>单边高度硬上限：WPF BitmapSource 与 PNG 编码器在超大高度上会失败。</summary>
    public const int MaxHardHeight = 16384;

    /// <summary>
    /// 画布总像素预算：1 亿像素（约 400MB 的 BGRA）。
    /// 注意这是**像素**不是字节——按字节算会和规格里的高度换算式对不上。
    /// </summary>
    public const long MaxCanvasPixels = 100L * 1000 * 1000;

    public static void ValidateFrameSize(int w, int h)
    {
        if (w <= 0 || h <= 0)
            throw new ArgumentOutOfRangeException(nameof(w), $"帧尺寸无效：{w}x{h}");
    }

    /// <summary>长图高度上限 = min(16384, 像素预算 / 宽度)。</summary>
    public static int MaxCanvasHeight(int width, int requested)
    {
        if (width <= 0) return 0;
        var byPixels = (int)Math.Min(MaxHardHeight, MaxCanvasPixels / width);
        return Math.Min(Math.Max(1, requested), byPixels);
    }
}

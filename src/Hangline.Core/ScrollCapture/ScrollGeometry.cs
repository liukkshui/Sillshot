namespace Hangline.Core.ScrollCapture;

/// <summary>长截图的尺寸校验与上限换算（纯逻辑，不碰 Win32，可单测）。</summary>
public static class ScrollGeometry
{
    /// <summary>
    /// 单边高度硬上限：WPF BitmapSource 与 PNG 编码器在超大高度上会失败
    /// （部分 GPU/驱动在 16384 以上直接拒绝，16384 是各家都吃得下的安全值）。
    /// </summary>
    public const int MaxHardHeight = 16384;

    /// <summary>
    /// 画布总像素预算：100 兆像素。
    /// 注意这不是「100MB 字节」：BGRA 每像素 4 字节，按此预算跑满约为 400MB 位图内存，
    /// 真正的尺寸护栏仍是 <see cref="MaxHardHeight"/>；像素预算只负责挡住超宽屏叠超高图。
    /// 取十进制 1e8 而非 1024 进制，是为了和长截图高度换算的取整口径保持一致。
    /// </summary>
    public const long MaxCanvasPixels = 100L * 1000 * 1000;

    /// <summary>画布总字节数预算（BGRA 4 字节/像素），用于估算内存占用。</summary>
    public const long MaxCanvasBytes = MaxCanvasPixels * 4;

    /// <summary>帧尺寸必须为正：0 或负数会让 CreateDIBSection / BitBlt 静默产出空图。</summary>
    public static void ValidateFrameSize(int w, int h)
    {
        if (w <= 0 || h <= 0)
            throw new ArgumentOutOfRangeException(nameof(w), $"帧尺寸无效：{w}x{h}");
    }

    /// <summary>
    /// 长图高度上限 = min(16384, 像素预算 / 宽度)。
    /// 宽度非法（≤0）返回 0；请求高度非正时按 1 行兜底（0 行画布连 BitmapSource 都建不出来）。
    /// </summary>
    public static int MaxCanvasHeight(int width, int requested)
    {
        if (width <= 0) return 0;
        var byPixels = (int)Math.Min(MaxHardHeight, MaxCanvasPixels / width);
        return Math.Min(Math.Max(1, requested), byPixels);
    }
}

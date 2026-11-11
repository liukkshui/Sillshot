namespace Hangline.Core;

/// <summary>
/// 一次裁剪的结果：BGRA32 像素 + **实际**落点与尺寸（都已夹到图像边界内）。
///
/// 为什么要带回 <see cref="X"/> / <see cref="Y"/>：调用方请求的矩形可能有一半在图外
/// （擦除框拖到黑边上就是这种情况），夹取之后原点会平移。如果只拿回宽高，绘制时仍按
/// 原始原点定位，那块原图就会被**拉伸**着铺到错误的位置上——看起来像「擦除露出了别人的像素」。
/// </summary>
public readonly record struct PixelCrop(byte[] Pixels, int X, int Y, int Width, int Height)
{
    /// <summary>宽/高 ≤ 0 表示这块与图像完全没有交集（没有可用的像素）。</summary>
    public bool IsEmpty => Width <= 0 || Height <= 0
        || Pixels is null || Pixels.Length < Width * Height * 4;
}

/// <summary>
/// 马赛克取色（v0.5.1）：**预览与烘焙共用的唯一一份**「按块取平均色」实现。
///
/// 为什么必须抽出来共用：v0.5.0 之前预览只往画布上盖一层半透明灰块，像素化只在烘焙时
/// 由 <c>AnnotationRenderer.PixelateRect</c> 做，于是用户拖动时看到的是灰块、松手后才变成
/// 真马赛克——反馈就是「马赛克就是一个灰色的块」。要让预览看起来就是最终效果，两边必须
/// 逐字节走同一套取色逻辑。各自实现一份（哪怕公式看起来一样）迟早会在裁剪规则、取整方向
/// 或 alpha 处理上分叉，表现为「松手的一瞬间颜色/块边界跳一下」。
///
/// 本类刻意<b>不依赖 WPF</b>（不碰 <c>BitmapSource</c> / <c>Color</c>）：入参就是 BGRA32
/// 字节数组，于是它能被 Core 单测直接覆盖，也能被烘焙（AnnotationRenderer）与预览
/// （MosaicAnnotation）两边同时调用。
/// </summary>
public static class MosaicSampler
{
    /// <summary>
    /// 取 <paramref name="x"/>,<paramref name="y"/>,<paramref name="w"/>,<paramref name="h"/>
    /// 这块区域的 BGR(A) 平均值。区域会裁剪到图像边界。
    ///
    /// 返回 <c>(0,0,0,0)</c> 表示这块与图像没有任何交集——调用方应当<b>跳过绘制</b>，
    /// 而不是画一块全透明（烘焙时那块也一个像素都不会改，跳过才是同一语义）。
    /// 需要区分「没交集」与「平均色恰好是 0」时用 <see cref="TryAverageColor"/>。
    /// </summary>
    /// <param name="source">BGRA32 像素缓冲（长度应为 srcW*srcH*4）。</param>
    /// <param name="srcW">源图宽。</param>
    /// <param name="srcH">源图高。</param>
    public static (byte B, byte G, byte R, byte A) AverageColor(
        byte[] source, int srcW, int srcH, int x, int y, int w, int h)
    {
        TryAverageColor(source, srcW, srcH, x, y, w, h, out var color);
        return color;
    }

    /// <summary>
    /// 同 <see cref="AverageColor"/>，但用返回值区分「取到了」与「块完全在图外」。
    ///
    /// 累加用 <c>long</c>：4K×4K 的整块区域上限是 1600 万像素 × 255 ≈ 4.3e9，
    /// 已经越过 <c>int</c> 上限，用 int 累加会静默溢出成负数再截断成错误的颜色。
    /// 单块（blockSize 一般 ≤ 34）其实int 够用，但这里是公共函数，不能假设调用方的块大小。
    /// </summary>
    public static bool TryAverageColor(
        byte[] source, int srcW, int srcH, int x, int y, int w, int h,
        out (byte B, byte G, byte R, byte A) color)
    {
        color = default;

        if (source is null || srcW <= 0 || srcH <= 0) return false;
        // 长度不足时宁可返回「没取到」，也不越界读（调用方传错尺寸不该炸进程）。
        if (source.Length < (long)srcW * srcH * 4) return false;

        // 裁剪到图像边界。用 long 算右/下边界：x + w 在极端入参下会溢出 int。
        var x0 = Math.Max(0, x);
        var y0 = Math.Max(0, y);
        var x1 = (int)Math.Min(srcW, (long)x + w);
        var y1 = (int)Math.Min(srcH, (long)y + h);
        if (x1 <= x0 || y1 <= y0) return false;

        long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
        long count = 0;
        var stride = srcW * 4;

        for (var yy = y0; yy < y1; yy++)
        {
            var row = yy * stride;
            for (var xx = x0; xx < x1; xx++)
            {
                var i = row + xx * 4;
                sumB += source[i];
                sumG += source[i + 1];
                sumR += source[i + 2];
                sumA += source[i + 3];
                count++;
            }
        }

        // count 一定 > 0（上面已排除空区域）。
        color = (
            (byte)(sumB / count),
            (byte)(sumG / count),
            (byte)(sumR / count),
            (byte)(sumA / count));
        return true;
    }

    /// <summary>
    /// 把源图的一块**拷**出来（BGRA32，行连续无 padding）。区域裁剪到图像边界。
    ///
    /// 擦除预览要用它：擦除的语义是「这块露出原图」，所以预览必须能拿到那块原图像素。
    /// 拷而不是原地引用，是因为返回值要交给 <c>BitmapSource.Create</c> 做一张冻结位图，
    /// 那条路径会持有这块内存，不能是源缓冲的一个切片。
    /// </summary>
    public static PixelCrop Crop(
        byte[] source, int srcW, int srcH, int x, int y, int w, int h)
    {
        if (source is null || srcW <= 0 || srcH <= 0)
        {
            return new PixelCrop(Array.Empty<byte>(), 0, 0, 0, 0);
        }
        if (source.Length < (long)srcW * srcH * 4)
        {
            return new PixelCrop(Array.Empty<byte>(), 0, 0, 0, 0);
        }

        var x0 = Math.Max(0, x);
        var y0 = Math.Max(0, y);
        var x1 = (int)Math.Min(srcW, (long)x + w);
        var y1 = (int)Math.Min(srcH, (long)y + h);
        if (x1 <= x0 || y1 <= y0)
        {
            return new PixelCrop(Array.Empty<byte>(), 0, 0, 0, 0);
        }

        var cw = x1 - x0;
        var ch = y1 - y0;
        var pixels = new byte[cw * ch * 4];
        var srcStride = srcW * 4;
        var dstStride = cw * 4;

        for (var yy = 0; yy < ch; yy++)
        {
            // 逐行拷：源缓冲可能比这块宽得多，不能一次 Array.Copy 过去。
            Array.Copy(source, (y0 + yy) * srcStride + x0 * 4,
                pixels, yy * dstStride, dstStride);
        }

        return new PixelCrop(pixels, x0, y0, cw, ch);
    }
}

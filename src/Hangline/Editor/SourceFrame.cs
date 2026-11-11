namespace Hangline.Editor;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hangline.Core;

/// <summary>
/// 编辑器的「源图快照」（v0.5.1）：把同一张原图的三种表示绑成一个不可变对象。
///
/// 为什么需要它：马赛克与橡皮擦的预览都必须读**原图像素**——
/// - 马赛克要按块取平均色（<see cref="MosaicSampler"/> 只吃 BGRA 字节）；
/// - 橡皮擦要「露出原图」，得真的把那块原图裁出来画到画布上。
///
/// 三条路径（烘焙、马赛克预览、擦除预览）如果各自去 <c>BitmapSource.CopyPixels</c>，
/// 除了重复开销，更麻烦的是三份像素可能来自不同的格式转换（Pbgra32 / Bgr24 / 预乘 alpha），
/// 于是预览的块色与烘焙的对不上。集中成一个对象、进编辑器时转一次，就只有一个真相。
///
/// <see cref="Bitmap"/> 是惰性建的：只有擦除预览真要用裁剪位图时才会转，
/// 一次都没用橡皮的用户不付这份内存。
/// </summary>
public sealed class SourceFrame
{
    /// <summary>BGRA32 像素，行连续、步长 = Width*4。</summary>
    public byte[] Pixels { get; }

    /// <summary>原图宽（像素）。</summary>
    public int Width { get; }

    /// <summary>原图高（像素）。</summary>
    public int Height { get; }

    private readonly BitmapSource? _bitmap;
    private readonly object _gate = new();

    /// <summary>
    /// 用已经转好的 BGRA 像素构造（编辑器走这条：只要转一次，
    /// 马赛克与橡皮擦共用同一份字节）。
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="pixels"/> 为 null。</exception>
    /// <exception cref="ArgumentException">尺寸非正，或缓冲长度不足 Width*Height*4。</exception>
    public SourceFrame(byte[] pixels, int width, int height, BitmapSource? bitmap = null)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentException($"源图尺寸必须为正，实际 {width}×{height}。", nameof(width));
        }

        // long 相乘：宽×高×4 在极端尺寸下会溢出 int。
        var needed = (long)width * height * 4;
        if (pixels.Length < needed)
        {
            throw new ArgumentException(
                $"像素缓冲长度不足：需要 {needed} 字节，实际 {pixels.Length}。", nameof(pixels));
        }

        Pixels = pixels;
        Width = width;
        Height = height;
        _bitmap = bitmap;
    }

    /// <summary>
    /// 从一份现成的 <see cref="BitmapSource"/> 构造：内部统一转成 Bgra32。
    ///
    /// 转换失败会抛（而不是静默返回 null）：调用方应当捕获并退回"无源图"的预览路径，
    /// 由它决定是画灰块还是什么都不画——这种降级决策不适合藏在构造函数里。
    /// </summary>
    public static SourceFrame FromBitmap(BitmapSource source)
    {
        ArgumentNullException.ThrowIfNull(source);

        var w = source.PixelWidth;
        var h = source.PixelHeight;
        if (w <= 0 || h <= 0)
        {
            throw new ArgumentException($"位图尺寸必须为正，实际 {w}×{h}。", nameof(source));
        }

        // 统一转 Bgra32：源图可能是 Pbgra32 / Bgr24 / 各种格式，
        // MosaicSampler 只认 BGRA 四通道，裁剪位图也只能从这一份出。
        var converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var stride = w * 4;
        var buffer = new byte[stride * h];
        converted.CopyPixels(buffer, stride, 0);

        return new SourceFrame(buffer, w, h, converted);
    }

    /// <summary>
    /// 整张原图的位图（擦除预览的裁剪源）。
    ///
    /// 这里**不惰性转换**：<see cref="FromBitmap"/> 已经转过一次并存下了，
    /// 没有位图就返回 null（此时擦除预览退回"只画淡边框"）。
    /// 惰性转换需要写锁且返回可空，反而把"有没有"这件事变得含糊。
    /// </summary>
    public BitmapSource? Bitmap => _bitmap;

    /// <summary>
    /// 裁一块原图出来做冻结位图（擦除预览用）。空交集返回 null。
    ///
    /// 冻结（Freeze）后可以跨线程共享、也让 WPF 不必每次重建渲染资源——预览每帧都调，
    /// 不冻结会明显拖慢拖动。
    /// </summary>
    public BitmapSource? CropBitmap(int x, int y, int w, int h)
    {
        if (!TryCropToInt32Rect(x, y, w, h, out var rect)) return null;

        var crop = MosaicSampler.Crop(Pixels, Width, Height, rect.X, rect.Y, rect.Width, rect.Height);
        if (crop.IsEmpty) return null;

        try
        {
            var bmp = BitmapSource.Create(
                crop.Width, crop.Height, 96, 96,
                PixelFormats.Bgra32, null, crop.Pixels, crop.Width * 4);
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex)
        {
            // 单块裁剪失败不该让拖动预览炸掉（用户会连笔都画不了）。
            // 退回"只画淡边框"，并留一条日志而不是静默。
            Hangline.Diagnostics.Log.Debug($"擦除预览裁剪失败（{x},{y},{w},{h}）：{ex.GetType().Name}");
            return null;
        }
    }

    /// <summary>把浮点矩形收成 Int32Rect（四条边都夹进图像）。空交集返回 false。</summary>
    private bool TryCropToInt32Rect(int x, int y, int w, int h, out Int32Rect rect)
    {
        rect = default;
        if (!MosaicSampler.TryIntersect(Width, Height, x, y, w, h, out var area))
        {
            return false;
        }

        rect = new Int32Rect(
            (int)area.X, (int)area.Y, (int)area.Width, (int)area.Height);
        return rect.Width > 0 && rect.Height > 0;
    }

    /// <summary>
    /// 采样一个马赛克块的**裁剪后落点 + 平均色**。没有交集返回 false。
    ///
    /// 直接转发 <see cref="MosaicSampler.TrySampleTile"/>：预览与烘焙必须走同一个函数，
    /// 这里多包一层只是为了不让标注类自己去拼三份参数。
    /// </summary>
    public bool TrySampleTile(
        MosaicTile tile, out Rect2 area, out (byte B, byte G, byte R, byte A) color)
        => MosaicSampler.TrySampleTile(Pixels, Width, Height, tile, out area, out color);
}

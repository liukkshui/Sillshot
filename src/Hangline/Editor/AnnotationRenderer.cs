namespace Hangline.Editor;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hangline.Core;
using Hangline.Diagnostics;

/// <summary>
/// 把原图 + 标注**烘焙**成一张新位图（v0.3.2）。
///
/// 关键：马赛克必须真的做像素化（按块取平均色重画），而不是盖一层半透明灰罩子——
/// 用户用它遮敏感信息，灰罩子遮不住。
/// </summary>
public static class AnnotationRenderer
{
    public static BitmapSource Bake(BitmapSource source, IReadOnlyList<Annotation> annotations)
    {
        var w = source.PixelWidth;
        var h = source.PixelHeight;
        if (w <= 0 || h <= 0) return source;

        // 先把原图读成像素数组（马赛克要直接改像素）。
        var pixels = CopyPixels(source);

        // 0) 擦除剔除（v0.4.1 Task 6）：必须在动像素之前算出来，
        //    因为被擦掉的马赛克也不该再像素化。
        //
        //    擦除的语义是「让被覆盖的其它标注消失，露出底下原图」——**remove，不是涂白**。
        //    所以这里只算一份"应该画的标注列表"，后面的像素阶段与矢量阶段都用它。
        var erasers = ErasersOf(annotations);

        // 没有擦除标注时走快路径，连列表复制都省了（既有行为保持逐字不变）。
        // 擦除标注自身永远不参与绘制：它们只贡献剔除效果。
        // 不依赖"它的中心点会落进自己的区域所以被自己剔掉"——那个推断对弯曲的
        // 画笔轨迹不成立（L 形轨迹的包围盒中心离轨迹有几十像素，可能不被自己覆盖）。
        // 水印是**显式不可擦除**的（v0.4.1 最终审阅 I-3）：它铺满整图，
        // 「擦掉一部分水印」没有意义。之前它只是靠 Bounds 极大（stepX*100 × stepY*100）
        // 让判定中心永远落空——那是几何巧合，调小步长就会静默失效。
        var toDraw = erasers.Count == 0
            ? annotations
            : RemoveErasers(EraseMask.Filter(
                annotations,
                erasers,
                a => new Rect2(a.Bounds.X, a.Bounds.Y, a.Bounds.Width, a.Bounds.Height),
                a => a is WatermarkAnnotation));

        // 1) 马赛克先改像素（必须在画标注之前，否则线会被块化）。
        foreach (var a in toDraw.OfType<MosaicAnnotation>())
        {
            // 微信风格的涂抹式马赛克：按轨迹覆盖的块逐个像素化。
            var brush = MosaicBrush.ComputeTiles(a.Path, a.Radius, a.BlockSize);
            foreach (var t in brush.Tiles)
            {
                PixelateRect(pixels, w, h, t, a.BlockSize);
            }
        }

        // 1b) 滤镜族改像素（v0.4.1 Task 7）：与马赛克同在像素阶段，紧跟其后。
        //
        //     必须用 **toDraw**（擦除剔除后的列表）而不是 annotations，
        //     否则被擦掉的滤镜还在改像素——擦除在那块就完全失效了。
        foreach (var a in toDraw.OfType<RectFilterAnnotation>())
        {
            ImageFilters.Apply(
                pixels, w, h,
                new Rect2(a.Rect.X, a.Rect.Y, a.Rect.Width, a.Rect.Height),
                a.Kind, a.Strength);
        }

        // 画笔滤镜：沿用马赛克的块划分，逐块施加——块就是作用区域。
        // 一条长轨迹块数可能上千，所以这里用 BrushKind（高斯模糊在画笔模式下退化为
        // 马赛克，避免每块重复算边界而变慢 + 块间接缝）。
        foreach (var a in toDraw.OfType<PenFilterAnnotation>())
        {
            var brush = MosaicBrush.ComputeTiles(a.Path, a.Radius, a.BlockSize);
            var kind = ImageFilters.BrushKind(a.Kind);
            foreach (var t in brush.Tiles)
            {
                ImageFilters.Apply(
                    pixels, w, h,
                    new Rect2(t.X, t.Y, t.Width, t.Height),
                    kind, a.Strength);
            }
        }

        // 1c) 画笔高亮（v0.4.1 Task 11）：**轨迹带以内保持明亮、带以外压暗**。
        //
        //     必须在这里（像素阶段、矢量标注之前）：它的语义就是改像素。
        //     也必须用 toDraw（擦除剔除之后）——否则被擦掉的画笔高亮还在压暗，
        //     擦除在那块就完全失效了（与 Task 7 的滤镜同一个坑）。
        //
        //     选型说明见 PenHighlightMask 的类注释：几何 EvenOdd 挖洞要 300+
        //     个子几何（一条长轨迹的块数），拖动重绘会卡；且块边缘是 9px 阶梯，
        //     亮区比笔刷宽一圈。像素法 O(宽×高)、边界干净、能给字节级证据。
        foreach (var a in toDraw.OfType<PenHighlightAnnotation>())
        {
            a.ApplyToPixels(pixels, w, h);
        }

        // 2) 改完像素后重新组一张位图，再在上面画矢量标注。
        var mosaicApplied = new WriteableBitmap(
            BitmapSource.Create(w, h, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, pixels, w * 4));
        mosaicApplied.Freeze();

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(mosaicApplied, new Rect(0, 0, w, h));

            // 2b) 放大镜抠图（v0.4.1 Task 10）——**必须在矢量标注之前**。
            //
            //     镜片里显示的应该是"原图那块区域的放大"，而不是"已经画上标注的图"。
            //     RenderOpen 里先 DrawImage 再画矢量，所以这段必须夹在两者之间：
            //     放在 foreach 之后就抠到别人的线了（这正是本任务最容易翻车的点）。
            //
            //     源矩形一律走 MagnifierGeometry.IntegerSourceRect —— CroppedBitmap
            //     的矩形一旦越界或宽高为 0 就直接抛，这是本任务唯一的崩溃风险点。
            foreach (var a in toDraw.OfType<MagnifierAnnotation>())
            {
                var map = a.Mapping(w, h);
                if (map.Factor <= 0) continue;          // 退化：跳过，绝不画越界/0尺寸的东西

                var src = MagnifierGeometry.IntegerSourceRect(map, w, h);
                if (src.Width < 1 || src.Height < 1) continue;

                BitmapSource scaled;
                try
                {
                    var cropped = new CroppedBitmap(mosaicApplied,
                        new Int32Rect(src.X, src.Y, src.Width, src.Height));
                    scaled = new TransformedBitmap(cropped, new ScaleTransform(
                        map.Target.Width / src.Width,
                        map.Target.Height / src.Height));
                    scaled.Freeze();
                }
                catch (Exception ex)
                {
                    // 单块放大失败不该让整张烘焙失败（用户会连自己的笔迹一起丢）。
                    // 但也不能静默：留一条日志，跳过这块。
                    Log.Error($"放大镜抠图失败（{src.X},{src.Y},{src.Width},{src.Height}）", ex);
                    continue;
                }

                dc.DrawImage(scaled, new Rect(
                    map.Target.X, map.Target.Y, map.Target.Width, map.Target.Height));
            }

            // 整张原图的矩形（原图像素坐标）。压暗整图 / 选区挖洞类标注需要它。
            var imageBounds = new Rect(0, 0, w, h);
            foreach (var a in toDraw)
            {
                if (a is MosaicAnnotation) continue;      // 已经在像素层做过
                if (a is FilterAnnotation) continue;     // 滤镜族同理（Task 7）
                // 放大镜**不** continue：像素已在 2b) 贴过，但它的 Draw 只画边框/引线，
                // 矢量部分仍然要走这里（否则镜片没有边框，用户看不出哪块被放大了）。
                a.Draw(dc, imageBounds);
            }
        }

        var rtb = new RenderTargetBitmap(w, h, source.DpiX, source.DpiY, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>
    /// 收集列表里所有擦除标注的区域（v0.4.1 Task 6）。没有擦除标注时返回空列表，
    /// 让 <see cref="EraseMask.Filter"/> 走"原样返回"的快路径。
    /// </summary>
    private static IReadOnlyList<EraseRegion> ErasersOf(IReadOnlyList<Annotation> annotations)
    {
        var regions = new List<EraseRegion>();
        foreach (var a in annotations)
        {
            if (a is EraserAnnotation e) regions.Add(e.ToRegion());
        }
        return regions;
    }

    /// <summary>
    /// 从列表里去掉擦除标注本身：它们不画任何东西，只贡献剔除效果。
    /// </summary>
    private static IReadOnlyList<Annotation> RemoveErasers(IReadOnlyList<Annotation> annotations)
    {
        var kept = new List<Annotation>(annotations.Count);
        foreach (var a in annotations)
        {
            if (a is EraserAnnotation) continue;
            kept.Add(a);
        }
        return kept;
    }


    private static byte[] CopyPixels(BitmapSource source)
    {
        // 统一转成 Bgra32，后面的像素运算才不用管各种格式。
        var converted = source.Format == PixelFormats.Bgra32
            ? source
            : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);

        var stride = converted.PixelWidth * 4;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    /// <summary>
    /// 把指定矩形区域按 blockSize 块化：每块取块内平均色，再填满该块。
    /// </summary>
    private static void Pixelate(byte[] pixels, int imgW, int imgH, Rect area, int blockSize)
    {
        // 裁剪到图像边界。
        var x0 = Math.Max(0, (int)Math.Floor(area.X));
        var y0 = Math.Max(0, (int)Math.Floor(area.Y));
        var x1 = Math.Min(imgW, (int)Math.Ceiling(area.Right));
        var y1 = Math.Min(imgH, (int)Math.Ceiling(area.Bottom));
        if (x1 <= x0 || y1 <= y0) return;

        var tiles = MosaicTiles.Compute(x0, y0, x1 - x0, y1 - y0, blockSize);
        foreach (var t in tiles.Tiles)
        {
            PixelateRect(pixels, imgW, imgH, t, blockSize);
        }
    }

    /// <summary>把一个块内的像素取平均色再填平（涂抹式马赛克逐块调用它）。</summary>
    private static void PixelateRect(byte[] pixels, int imgW, int imgH, MosaicTile tile, int blockSize)
    {
        var x0 = Math.Max(0, tile.X);
        var y0 = Math.Max(0, tile.Y);
        var x1 = Math.Min(imgW, tile.X + tile.Width);
        var y1 = Math.Min(imgH, tile.Y + tile.Height);
        if (x1 <= x0 || y1 <= y0) return;

        long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
        var count = 0;

        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = (y * imgW + x) * 4;
                sumB += pixels[i];
                sumG += pixels[i + 1];
                sumR += pixels[i + 2];
                sumA += pixels[i + 3];
                count++;
            }
        }

        if (count == 0) return;
        var b = (byte)(sumB / count);
        var g = (byte)(sumG / count);
        var r = (byte)(sumR / count);
        var a = (byte)(sumA / count);

        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
            {
                var i = (y * imgW + x) * 4;
                pixels[i] = b;
                pixels[i + 1] = g;
                pixels[i + 2] = r;
                pixels[i + 3] = a;
            }
        }
    }
}

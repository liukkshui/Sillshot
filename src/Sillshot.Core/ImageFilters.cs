namespace Sillshot.Core;

/// <summary>滤镜种类（对应 Snow Shot 的 SnowCanvasFilterType 子集）。</summary>
public enum FilterKind
{
    /// <summary>马赛克：按块取平均色填平。</summary>
    Mosaic,

    /// <summary>高斯模糊：三次盒式模糊近似（可分离两趟）。</summary>
    GaussianBlur,

    /// <summary>灰度：0.299R + 0.587G + 0.114B。</summary>
    Grayscale,

    /// <summary>反相：255 - v（只 RGB，A 不变）。</summary>
    Invert,

    /// <summary>亮度：加法提亮，clamp 0..255。</summary>
    Brightness,

    /// <summary>浮雕：128 + strength * (p(x,y) - p(x-1,y-1))，灰底。</summary>
    Emboss,
}

/// <summary>
/// 像素滤镜（v0.4.1 Task 7）。全部就地修改 BGRA32 缓冲区。
///
/// **最重要的不变量：<c>strength = 0 必须是无操作**（逐字节不动）。
/// 用户轻轻一点就整块糊掉是最难解释的 bug，所以入口第一件事就是把
/// 0（以及负数、NaN）直接 return 掉，绝不让任何滤镜有机会"顺手"改像素。
///
/// 设计取舍：
/// - 先把作用区域**拷出一份区域缓冲**，在缓冲上就地运算，算完再写回。
///   这样模糊 / 浮雕可以放心读"原像素"（不必担心写入污染后续读取），
///   区域外的像素也保证一个都不动。
/// - 模糊只糊 RGB，A 通道原样保留：截图 alpha 通常恒为 255，糊它没有意义，
///   保留还能避免半透明边缘被糊出脏边。
/// </summary>
public static class ImageFilters
{
    /// <summary>
    /// 对 <paramref name="area"/> 区域施加滤镜。区域会裁剪到图像边界。
    /// </summary>
    /// <param name="bgra">BGRA32 像素（长度 = w*h*4）。</param>
    /// <param name="w">图宽。</param>
    /// <param name="h">图高。</param>
    /// <param name="area">作用区域（像素）。</param>
    /// <param name="kind">滤镜种类。</param>
    /// <param name="strength">强度 0..1。**0 = 完全不动**。</param>
    public static void Apply(byte[] bgra, int w, int h, Rect2 area, FilterKind kind, double strength)
    {
        if (bgra is null || w <= 0 || h <= 0) return;
        // 长度不足时宁可什么都不做，也不越界写（调用方传错尺寸不该炸进程）。
        if (bgra.Length < w * h * 4) return;

        // ---- 核心不变量：strength = 0 是无操作 ----
        // NaN 也归进"无操作"：NaN 参与任何比较都是 false，漏掉它就会一路算成 0 字节。
        if (double.IsNaN(strength) || strength <= 0.0) return;
        // 上限夹到 1：调用方传 2.0 不该让块大小算到 34。
        var s = strength >= 1.0 ? 1.0 : strength;

        // 区域坐标必须是有限值：NaN / ∞ 参与 (int) 转换会得到 INT_MIN 之类的怪值，
        // 后续 Math.Max/Min 的计算就完全不可信了，直接当"无操作"。
        if (!double.IsFinite(area.X) || !double.IsFinite(area.Y)
            || !double.IsFinite(area.Width) || !double.IsFinite(area.Height))
        {
            return;
        }

        // 裁剪到图像边界（floor 起点、ceil 终点：部分覆盖的像素也算进来）。
        var x0 = Math.Max(0, (int)Math.Floor(area.X));
        var y0 = Math.Max(0, (int)Math.Floor(area.Y));
        var x1 = Math.Min(w, (int)Math.Ceiling(area.X + area.Width));
        var y1 = Math.Min(h, (int)Math.Ceiling(area.Y + area.Height));
        if (x1 <= x0 || y1 <= y0) return;

        var rw = x1 - x0;
        var rh = y1 - y0;

        // 拷出区域：滤镜都在区域缓冲上就地运算，最后整块写回。
        var region = new byte[rw * rh * 4];
        if (rw == w && x0 == 0)
        {
            // 整行宽度（最常见的整图滤镜）：一次大块拷贝比逐行循环快。
            Array.Copy(bgra, y0 * w * 4, region, 0, rh * w * 4);
        }
        else
        {
            for (var y = 0; y < rh; y++)
            {
                Array.Copy(bgra, ((y0 + y) * w + x0) * 4, region, y * rw * 4, rw * 4);
            }
        }

        switch (kind)
        {
            case FilterKind.Mosaic:
                ApplyMosaic(region, rw, rh, s);
                break;
            case FilterKind.GaussianBlur:
                ApplyBlur(region, rw, rh, s);
                break;
            case FilterKind.Grayscale:
                ApplyGrayscale(region, s);
                break;
            case FilterKind.Invert:
                ApplyInvert(region, s);
                break;
            case FilterKind.Brightness:
                ApplyBrightness(region, s);
                break;
            case FilterKind.Emboss:
                ApplyEmboss(region, rw, rh, s);
                break;
            default:
                // 未知种类：不写回，保持"什么都不做"。
                return;
        }

        // 写回（与拷出时同样的两种路径）。
        if (rw == w && x0 == 0)
        {
            Array.Copy(region, 0, bgra, y0 * w * 4, rh * w * 4);
        }
        else
        {
            for (var y = 0; y < rh; y++)
            {
                Array.Copy(region, y * rw * 4, bgra, ((y0 + y) * w + x0) * 4, rw * 4);
            }
        }
    }

    /// <summary>马赛克块大小：<c>max(2, round(2 + strength * 16))</c>。</summary>
    public static int MosaicBlockSize(double strength)
    {
        var s = double.IsNaN(strength) ? 0.0 : Math.Clamp(strength, 0.0, 1.0);
        return Math.Max(2, (int)Math.Round(2 + s * 16));
    }

    /// <summary>高斯模糊半径：<c>max(1, round(strength * 12))</c>。</summary>
    public static int BlurRadius(double strength)
    {
        var s = double.IsNaN(strength) ? 0.0 : Math.Clamp(strength, 0.0, 1.0);
        return Math.Max(1, (int)Math.Round(s * 12));
    }

    // ---------------- 各滤镜实现（全部作用在区域缓冲上） ----------------

    /// <summary>
    /// 马赛克：按块取平均色填平。切块复用既有 <see cref="MosaicTiles.Compute"/>，
    /// 保证与 <c>AnnotationRenderer.Pixelate</c> 的块划分**完全一致**
    /// （从区域左上角起按 blockSize 对齐）。
    /// </summary>
    private static void ApplyMosaic(byte[] region, int rw, int rh, double strength)
    {
        var block = MosaicBlockSize(strength);
        var tiles = MosaicTiles.Compute(0, 0, rw, rh, block);

        foreach (var t in tiles.Tiles)
        {
            var tx0 = t.X;
            var ty0 = t.Y;
            var tx1 = Math.Min(rw, t.X + t.Width);
            var ty1 = Math.Min(rh, t.Y + t.Height);
            if (tx1 <= tx0 || ty1 <= ty0) continue;

            long sumB = 0, sumG = 0, sumR = 0, sumA = 0;
            var count = 0;
            for (var y = ty0; y < ty1; y++)
            {
                var row = y * rw * 4;
                for (var x = tx0; x < tx1; x++)
                {
                    var i = row + x * 4;
                    sumB += region[i];
                    sumG += region[i + 1];
                    sumR += region[i + 2];
                    sumA += region[i + 3];
                    count++;
                }
            }
            if (count == 0) continue;

            var b = (byte)(sumB / count);
            var g = (byte)(sumG / count);
            var r = (byte)(sumR / count);
            var a = (byte)(sumA / count);

            for (var y = ty0; y < ty1; y++)
            {
                var row = y * rw * 4;
                for (var x = tx0; x < tx1; x++)
                {
                    var i = row + x * 4;
                    region[i] = b;
                    region[i + 1] = g;
                    region[i + 2] = r;
                    region[i + 3] = a;
                }
            }
        }
    }

    /// <summary>
    /// 高斯模糊：**三次盒式模糊近似**，每次都是可分离的两趟（先横后竖）。
    ///
    /// 为什么必须可分离：朴素二维卷积是 O(N·R²)，1000×1000 + 半径 12 就是
    /// 1M × 625 ≈ 6 亿次乘加，界面直接卡死；可分离后每趟滑动窗口是 O(N)，
    /// 六趟（3 次 × 横竖）总计约 6M 次加法。
    ///
    /// 半径语义：三次各用半径 R 的盒式，叠加后的等效高斯 σ ≈ R，
    /// 与「半径 R 的高斯」视觉一致（支撑范围略大一点，但模糊程度对得上）。
    /// </summary>
    private static void ApplyBlur(byte[] region, int rw, int rh, double strength)
    {
        var r = BlurRadius(strength);
        var tmp = new byte[region.Length];

        for (var pass = 0; pass < 3; pass++)
        {
            BoxBlurHorizontal(region, tmp, rw, rh, r);
            BoxBlurVertical(tmp, region, rw, rh, r);
        }
    }

    /// <summary>
    /// 横向盒式模糊（滑动窗口 O(N)），三通道 RGB 同时算，A 原样带过去。
    /// 边界用 clamp（复制边缘像素）：不引入黑边，也不会因为越界读而崩。
    /// </summary>
    private static void BoxBlurHorizontal(byte[] src, byte[] dst, int rw, int rh, int r)
    {
        var n = 2 * r + 1;
        var maxX = rw - 1;

        for (var y = 0; y < rh; y++)
        {
            var row = y * rw * 4;

            // 初始窗口：以 x=0 为中心，越界部分 clamp 到边缘。
            int sb = 0, sg = 0, sr = 0;
            for (var k = -r; k <= r; k++)
            {
                var xx = k < 0 ? 0 : (k > maxX ? maxX : k);
                var i = row + xx * 4;
                sb += src[i];
                sg += src[i + 1];
                sr += src[i + 2];
            }

            for (var x = 0; x < rw; x++)
            {
                var o = row + x * 4;
                dst[o] = (byte)(sb / n);
                dst[o + 1] = (byte)(sg / n);
                dst[o + 2] = (byte)(sr / n);
                dst[o + 3] = src[o + 3];

                // 窗口右移一格：加进 x+r+1，移出 x-r。
                var addX = x + r + 1;
                if (addX > maxX) addX = maxX;
                var remX = x - r;
                if (remX < 0) remX = 0;

                var ia = row + addX * 4;
                var ir = row + remX * 4;
                sb += src[ia] - src[ir];
                sg += src[ia + 1] - src[ir + 1];
                sr += src[ia + 2] - src[ir + 2];
            }
        }
    }

    /// <summary>纵向盒式模糊（同一套滑动窗口，只是按列走）。</summary>
    private static void BoxBlurVertical(byte[] src, byte[] dst, int rw, int rh, int r)
    {
        var n = 2 * r + 1;
        var maxY = rh - 1;
        var stride = rw * 4;

        for (var x = 0; x < rw; x++)
        {
            var col = x * 4;

            int sb = 0, sg = 0, sr = 0;
            for (var k = -r; k <= r; k++)
            {
                var yy = k < 0 ? 0 : (k > maxY ? maxY : k);
                var i = yy * stride + col;
                sb += src[i];
                sg += src[i + 1];
                sr += src[i + 2];
            }

            for (var y = 0; y < rh; y++)
            {
                var o = y * stride + col;
                dst[o] = (byte)(sb / n);
                dst[o + 1] = (byte)(sg / n);
                dst[o + 2] = (byte)(sr / n);
                dst[o + 3] = src[o + 3];

                var addY = y + r + 1;
                if (addY > maxY) addY = maxY;
                var remY = y - r;
                if (remY < 0) remY = 0;

                var ia = addY * stride + col;
                var ir = remY * stride + col;
                sb += src[ia] - src[ir];
                sg += src[ia + 1] - src[ir + 1];
                sr += src[ia + 2] - src[ir + 2];
            }
        }
    }

    /// <summary>
    /// 灰度：<c>g = 0.299R + 0.587G + 0.114B</c>；
    /// <c>out = round(lerp(orig, g, strength))</c>，三通道都赋同一个值。
    ///
    /// 三个通道用**同一个** Lerp 结果，而不是各自 lerp：否则 strength=1 时
    /// 三个通道可能因为舍入差 1，视觉上是色偏。
    /// </summary>
    private static void ApplyGrayscale(byte[] region, double s)
    {
        for (var i = 0; i < region.Length; i += 4)
        {
            var b = region[i];
            var g0 = region[i + 1];
            var r = region[i + 2];

            // 权重和是 1：round 之后的灰度值仍落在 0..255。
            var gray = 0.299 * r + 0.587 * g0 + 0.114 * b;
            var v = (byte)Math.Clamp((int)Math.Round(gray), 0, 255);

            // 三个通道各自从 orig 出发 lerp 到同一个 <- v，s=1 时必然相等。
            region[i] = LerpToByte(b, v, s);
            region[i + 1] = LerpToByte(g0, v, s);
            region[i + 2] = LerpToByte(r, v, s);
            // A 不动
        }
    }

    /// <summary>反相：<c>v' = 255 - v</c>（只 RGB）；<c>out = lerp(orig, v', strength)</c>。</summary>
    private static void ApplyInvert(byte[] region, double s)
    {
        for (var i = 0; i < region.Length; i += 4)
        {
            var b = region[i];
            var g = region[i + 1];
            var r = region[i + 2];

            region[i] = LerpToByte(b, 255 - b, s);
            region[i + 1] = LerpToByte(g, 255 - g, s);
            region[i + 2] = LerpToByte(r, 255 - r, s);
            // A 不动
        }
    }

    /// <summary>
    /// 亮度：<c>v' = clamp(v + strength * 255, 0, 255)</c>——**加法**，不是乘法。
    /// Snow Shot 的 brightness 语义是提亮，strength=1 时整块到白。
    /// </summary>
    private static void ApplyBrightness(byte[] region, double s)
    {
        var delta = (int)Math.Round(s * 255);

        for (var i = 0; i < region.Length; i += 4)
        {
            region[i] = (byte)Math.Clamp(region[i] + delta, 0, 255);
            region[i + 1] = (byte)Math.Clamp(region[i + 1] + delta, 0, 255);
            region[i + 2] = (byte)Math.Clamp(region[i + 2] + delta, 0, 255);
            // A 不动
        }
    }

    /// <summary>
    /// 浮雕：<c>out = 128 + strength * (v(x,y) - v(x-1,y-1))</c>，对 R/G/B 各自做，clamp 0..255。
    ///
    /// 必须读**原像素**：就地读写会让后一行读到已经被改写过的上一行，结果变成累积误差。
    /// 所以先拷一份原图。strength 很小时整图会偏灰（128 是灰底），这与 Snow Shot 一致。
    /// </summary>
    private static void ApplyEmboss(byte[] region, int rw, int rh, double s)
    {
        var orig = region.ToArray();

        for (var y = 0; y < rh; y++)
        {
            var row = y * rw * 4;
            for (var x = 0; x < rw; x++)
            {
                var i = row + x * 4;

                // 左上邻居；越界（x=0 或 y=0）用 clamp 复制边缘，不引入黑边。
                var nx = x > 0 ? x - 1 : 0;
                var ny = y > 0 ? y - 1 : 0;
                var j = ny * rw * 4 + nx * 4;

                region[i] = EmbossByte(orig[i], orig[j], s);
                region[i + 1] = EmbossByte(orig[i + 1], orig[j + 1], s);
                region[i + 2] = EmbossByte(orig[i + 2], orig[j + 2], s);
                // A 不动
            }
        }
    }

    // ---------------- 小工具 ----------------

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>把「从 <paramref name="orig"/> 混到 <paramref name="target"/>」写成字节。</summary>
    private static byte LerpToByte(int orig, int target, double s)
    {
        var v = (int)Math.Round(orig + (target - orig) * s);
        return (byte)Math.Clamp(v, 0, 255);
    }

    /// <summary>浮雕的单通道输出：<c>128 + s * (v - neighbor)</c>，夹到 0..255。</summary>
    private static byte EmbossByte(byte v, byte neighbor, double s)
    {
        var delta = (int)v - (int)neighbor;
        var outv = (int)Math.Round(128 + s * delta);
        return (byte)Math.Clamp(outv, 0, 255);
    }

    /// <summary>
    /// 画笔模式下实际生效的滤镜种类（v0.4.1 Task 7 的已知取舍）。
    ///
    /// 画笔滤镜是**逐块**调 <see cref="Apply"/> 的，一条轨迹可能上千块。模糊在块上做
    /// 会重复计算块边界（每块都要为边缘 clamp 一次），既慢又在块与块之间留下接缝。
    /// 所以画笔模式下的高斯模糊**退化为马赛克**——视觉上同样"糊"，但是块化的糊，
    /// 而且块边界天然对齐，不会出接缝。
    ///
    /// 矩形滤镜不受此限：它只调一次 <see cref="Apply"/>，整块模糊一次算完。
    /// </summary>
    public static FilterKind BrushKind(FilterKind kind) =>
        kind == FilterKind.GaussianBlur ? FilterKind.Mosaic : kind;

    /// <summary>滤镜种类的简体中文名（UI 提示用）。</summary>
    public static string DisplayName(FilterKind kind) => kind switch
    {
        FilterKind.Mosaic => "马赛克",
        FilterKind.GaussianBlur => "高斯模糊",
        FilterKind.Grayscale => "灰度",
        FilterKind.Invert => "反相",
        FilterKind.Brightness => "亮度",
        FilterKind.Emboss => "浮雕",
        _ => "滤镜",
    };
}

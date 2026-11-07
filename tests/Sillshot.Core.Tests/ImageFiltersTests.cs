using System.Diagnostics;
using Sillshot.Core;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// 像素滤镜测试（v0.4.1 Task 7）。
///
/// 最重要的一条是 <see cref="StrengthZeroIsNoOp"/>：用户轻轻一点（强度落在 0）
/// 就整块糊掉，是最难解释的 bug。六种滤镜都必须逐字节不动。
/// </summary>
public class ImageFiltersTests
{
    private readonly ITestOutputHelper _out;

    public ImageFiltersTests(ITestOutputHelper output) => _out = output;

    /// <summary>六种滤镜，遍历测试用。</summary>
    private static readonly FilterKind[] AllKinds =
    {
        FilterKind.Mosaic,
        FilterKind.GaussianBlur,
        FilterKind.Grayscale,
        FilterKind.Invert,
        FilterKind.Brightness,
        FilterKind.Emboss,
    };

    // ---------------- 构造工具 ----------------

    /// <summary>造一张随机 BGRA 图（A 也随机，用来验证「A 不动」的滤镜）。</summary>
    private static byte[] MakeRandomImage(int w, int h, int seed = 20261107)
    {
        var rng = new Random(seed);
        var buf = new byte[w * h * 4];
        for (var i = 0; i < buf.Length; i++) buf[i] = (byte)rng.Next(256);
        return buf;
    }

    /// <summary>造一张纯色图。</summary>
    private static byte[] MakeSolidImage(int w, int h, byte b, byte g, byte r, byte a)
    {
        var buf = new byte[w * h * 4];
        for (var i = 0; i < buf.Length; i += 4)
        {
            buf[i] = b;
            buf[i + 1] = g;
            buf[i + 2] = r;
            buf[i + 3] = a;
        }
        return buf;
    }

    private static int Offset(int w, int x, int y) => (y * w + x) * 4;

    /// <summary>数「与原图逐字节不同」的像素个数。</summary>
    private static int ChangedPixelCount(byte[] before, byte[] after)
    {
        var count = 0;
        for (var i = 0; i < before.Length; i += 4)
        {
            if (before[i] != after[i] || before[i + 1] != after[i + 1]
                || before[i + 2] != after[i + 2] || before[i + 3] != after[i + 3])
            {
                count++;
            }
        }
        return count;
    }

    // ---------------- 1. 最重要的那条 ----------------

    /// <summary>
    /// 强度 0 = 完全无操作（逐字节不变）。六种滤镜各跑一次。
    /// 入口必须拦住 0，而不是「块大小算成 2」之类看起来像没变的巧合。
    /// </summary>
    [Fact]
    public void StrengthZeroIsNoOp()
    {
        const int w = 64, h = 48;
        var area = new Rect2(0, 0, w, h);

        foreach (var kind in AllKinds)
        {
            var pixels = MakeRandomImage(w, h);
            var before = pixels.ToArray();

            ImageFilters.Apply(pixels, w, h, area, kind, 0.0);

            Assert.Equal(before.Length, pixels.Length);
            for (var i = 0; i < before.Length; i++)
            {
                Assert.True(before[i] == pixels[i],
                    $"{kind} 在 strength=0 时改了第 {i} 个字节：{before[i]} → {pixels[i]}");
            }
        }
    }

    // ---------------- 2. 灰度 ----------------

    [Fact]
    public void GrayscaleMakesChannelsEqual()
    {
        const int w = 40, h = 30;
        var pixels = MakeRandomImage(w, h);

        ImageFilters.Apply(pixels, w, h, new Rect2(0, 0, w, h), FilterKind.Grayscale, 1.0);

        for (var i = 0; i < pixels.Length; i += 4)
        {
            Assert.True(pixels[i] == pixels[i + 1] && pixels[i + 1] == pixels[i + 2],
                $"偏移 {i} 的三个通道不相等：B={pixels[i]} G={pixels[i + 1]} R={pixels[i + 2]}");
        }
    }

    // ---------------- 3. 反相 ----------------

    [Fact]
    public void InvertFlipsValue()
    {
        const int w = 10, h = 10;
        var pixels = MakeSolidImage(w, h, b: 10, g: 10, r: 10, a: 77);

        ImageFilters.Apply(pixels, w, h, new Rect2(0, 0, w, h), FilterKind.Invert, 1.0);

        var i = Offset(w, 3, 3);
        Assert.Equal(245, pixels[i]);       // B: 255-10
        Assert.Equal(245, pixels[i + 1]);   // G
        Assert.Equal(245, pixels[i + 2]);   // R
        Assert.Equal(77, pixels[i + 3]);    // A 不动
    }

    // ---------------- 4. 亮度 ----------------

    [Fact]
    public void BrightnessRaisesValuesAndClamps()
    {
        const int w = 10, h = 10;
        // 200 + 0.5 * 255 = 327.5 → 必须夹到 255，而不是回绕成 71。
        var pixels = MakeSolidImage(w, h, b: 200, g: 200, r: 200, a: 200);

        ImageFilters.Apply(pixels, w, h, new Rect2(0, 0, w, h), FilterKind.Brightness, 0.5);

        var i = Offset(w, 2, 2);
        Assert.Equal(255, pixels[i]);
        Assert.Equal(255, pixels[i + 1]);
        Assert.Equal(255, pixels[i + 2]);
        // A 通道不受亮度影响。
        Assert.Equal(200, pixels[i + 3]);
    }

    // ---------------- 5. 马赛克 ----------------

    [Fact]
    public void MosaicMakesTilesUniform()
    {
        const int w = 64, h = 64;
        var pixels = MakeRandomImage(w, h);
        const double strength = 0.6;   // 块大小 = round(2 + 0.6*16) = 12

        ImageFilters.Apply(pixels, w, h, new Rect2(0, 0, w, h), FilterKind.Mosaic, strength);

        var block = Math.Max(2, (int)Math.Round(2 + strength * 16));
        Assert.True(block > 2, $"块大小应为 {block}，测试才有意义");

        // 从 (0,0) 起每个 block×block 块内所有像素必须完全相同（块对齐与既有
        // AnnotationRenderer.Pixelate 一致：从裁剪后的区域左上角开始切）。
        for (var ty = 0; ty < h; ty += block)
        {
            for (var tx = 0; tx < w; tx += block)
            {
                var first = Offset(w, tx, ty);
                for (var y = ty; y < Math.Min(h, ty + block); y++)
                {
                    for (var x = tx; x < Math.Min(w, tx + block); x++)
                    {
                        var i = Offset(w, x, y);
                        Assert.True(pixels[first] == pixels[i]
                                    && pixels[first + 1] == pixels[i + 1]
                                    && pixels[first + 2] == pixels[i + 2]
                                    && pixels[first + 3] == pixels[i + 3],
                            $"块({tx},{ty}) 内像素 ({x},{y}) 与块首不同");
                    }
                }
            }
        }
    }

    // ---------------- 6. 高斯模糊 ----------------

    [Fact]
    public void BlurReducesNeighbourDifference()
    {
        const int w = 100, h = 40;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = Offset(w, x, y);
                // 左右两半差 200：左半 20，右半 220（灰阶图，三通道相同）。
                var v = x < w / 2 ? (byte)20 : (byte)220;
                pixels[i] = v;
                pixels[i + 1] = v;
                pixels[i + 2] = v;
                pixels[i + 3] = 255;
            }
        }

        var leftBefore = (int)pixels[Offset(w, w / 2 - 1, 10)];
        var rightBefore = (int)pixels[Offset(w, w / 2, 10)];
        var diffBefore = rightBefore - leftBefore;
        Assert.Equal(200, diffBefore);

        ImageFilters.Apply(pixels, w, h, new Rect2(0, 0, w, h), FilterKind.GaussianBlur, 1.0);

        var leftAfter = (int)pixels[Offset(w, w / 2 - 1, 10)];
        var rightAfter = (int)pixels[Offset(w, w / 2, 10)];
        var diffAfter = Math.Abs(rightAfter - leftAfter);

        _out.WriteLine($"中缝两侧差：模糊前={diffBefore}，模糊后={diffAfter}（left={leftAfter}, right={rightAfter}）");
        Assert.True(diffAfter < diffBefore,
            $"模糊后中缝两侧应更接近：前 {diffBefore} → 后 {diffAfter}");
        // 中缝两侧都应该往中间靠（不是单纯整体偏移）。
        Assert.True(leftAfter > leftBefore, $"左侧应变亮：{leftBefore} → {leftAfter}");
        Assert.True(rightAfter < rightBefore, $"右侧应变暗：{rightBefore} → {rightAfter}");
    }

    // ---------------- 7. 区域裁剪 ----------------

    [Fact]
    public void AreaIsClampedToImage()
    {
        const int w = 20, h = 20;
        var pixels = MakeSolidImage(w, h, b: 100, g: 100, r: 100, a: 255);
        var before = pixels.ToArray();

        // 远超边界的区域：不抛、不越界写，整图被反相。
        ImageFilters.Apply(pixels, w, h, new Rect2(-50, -50, 500, 500), FilterKind.Invert, 1.0);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            Assert.Equal(155, pixels[i]);
        }

        // 部分覆盖：区域外的像素必须一个都不动。
        var pixels2 = before.ToArray();
        ImageFilters.Apply(pixels2, w, h, new Rect2(0, 0, 5, 5), FilterKind.Invert, 1.0);
        var inside = pixels2[Offset(w, 0, 0)];
        Assert.Equal(155, inside);
        var outside = pixels2[Offset(w, 6, 6)];
        Assert.Equal(100, outside);

        // 完全在边界外的区域：等于什么都没做。
        var pixels3 = before.ToArray();
        ImageFilters.Apply(pixels3, w, h, new Rect2(1000, 1000, 10, 10), FilterKind.Invert, 1.0);
        for (var i = 0; i < before.Length; i++) Assert.Equal(before[i], pixels3[i]);
    }

    // ---------------- 8. 极端强度 ----------------

    [Fact]
    public void NegativeOrHugeStrengthIsSafe()
    {
        const int w = 30, h = 20;
        foreach (var kind in AllKinds)
        {
            var pixels = MakeRandomImage(w, h);
            var before = pixels.ToArray();

            // 负数 = 无操作（不抛、不改）。
            ImageFilters.Apply(pixels, w, h, new Rect2(0, 0, w, h), kind, -1.0);
            for (var i = 0; i < before.Length; i++)
            {
                Assert.True(before[i] == pixels[i], $"{kind} 在 strength=-1 时改了像素");
            }

            // 2.0 夹到 1.0：不抛、不越界（数组长度不变即可）。
            ImageFilters.Apply(pixels, w, h, new Rect2(0, 0, w, h), kind, 2.0);
            Assert.Equal(before.Length, pixels.Length);
        }
    }

    // ---------------- 9. 探针：每种滤镜改了多少像素 ----------------

    /// <summary>
    /// 探针（把真实数字写进测试输出与报告）：200×100 随机 BGRA 上，
    /// 每种滤镜 strength=1 至少改动 1 个像素，strength=0 一个都不改。
    /// 顺便量一次 1000×1000 的高斯模糊耗时，证明可分离两趟不是"卡死"实现。
    /// </summary>
    [Fact]
    public void ProbeFiltersReportRealNumbers()
    {
        const int w = 200, h = 100;
        var area = new Rect2(0, 0, w, h);

        foreach (var kind in AllKinds)
        {
            var img = MakeRandomImage(w, h, seed: 42);
            var before = img.ToArray();

            ImageFilters.Apply(img, w, h, area, kind, 1.0);
            var changed1 = ChangedPixelCount(before, img);

            var img0 = MakeRandomImage(w, h, seed: 42);
            var before0 = img0.ToArray();
            ImageFilters.Apply(img0, w, h, area, kind, 0.0);
            var changed0 = ChangedPixelCount(before0, img0);

            _out.WriteLine($"{kind}: strength=1 → {changed1}/{w * h} 像素变了；strength=0 → {changed0}/{w * h} 像素变了");
            Assert.True(changed1 > 0, $"{kind} 在 strength=1 时应该改动像素");
            Assert.Equal(0, changed0);
        }

        // 灰度在 strength=1 时整块变成 R==G==B，顺便给出真实比例。
        var gray = MakeRandomImage(w, h, seed: 42);
        ImageFilters.Apply(gray, w, h, area, FilterKind.Grayscale, 1.0);
        var equal = 0;
        for (var i = 0; i < gray.Length; i += 4)
        {
            if (gray[i] == gray[i + 1] && gray[i + 1] == gray[i + 2]) equal++;
        }
        _out.WriteLine($"Grayscale strength=1: {equal}/{w * h} 像素 R==G==B");

        // 性能实测：1000×1000 的随机图，高斯模糊 strength=1（半径 12，三次盒式 × 可分离两趟）。
        const int big = 1000;
        var bigPixels = MakeRandomImage(big, big, seed: 7);
        var sw = Stopwatch.StartNew();
        ImageFilters.Apply(bigPixels, big, big, new Rect2(0, 0, big, big), FilterKind.GaussianBlur, 1.0);
        sw.Stop();
        _out.WriteLine($"GaussianBlur 1000x1000 strength=1: {sw.ElapsedMilliseconds} ms（{big * big} 像素）");
        Assert.True(sw.ElapsedMilliseconds < 3000, $"1000×1000 高斯模糊耗时 {sw.ElapsedMilliseconds} ms，过慢");
    }
}

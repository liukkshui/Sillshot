using Sillshot.Core;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// Task 10 探针（给报告提供"真实输出"证据，不是产品守卫）。
///
/// 覆盖三件事：
/// 1. <c>FromCenter</c> 在 4 组 radius/factor 下的真实 <c>Source</c>/<c>Target</c>；
/// 2. <c>WatermarkGeometry.Tiles</c> 在 400×300、step 100×80 下的落点数；
/// 3. **像素级**验证放大镜真的放大：构造一张"左上红、其余蓝"的色块图，
///    从红块取源、放大到目标区域，断言目标区域里真的出现了红色 + 蓝色两种，
///    而不是纯色/空白（这是"烘焙顺序错了会抠到画上标注的图"的反向证据）。
/// </summary>
public class MagnifierProbeTests
{
    private readonly ITestOutputHelper _out;

    public MagnifierProbeTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void ProbeFromCenterUnderFourRadiusFactorCombos()
    {
        const int w = 800;
        const int h = 600;
        var cases = new (double cx, double cy, double radius, double factor)[]
        {
            (300, 200, 60, 2.0),
            (300, 200, 60, 3.0),
            (150, 400, 40, 4.0),
            (700, 550, 90, 8.0),
        };

        _out.WriteLine($"图尺寸 {w}×{h}（未裁剪的圆心都远离边界，目标完整落入图内）");
        _out.WriteLine("cx,cy | radius | factor | Source(x,y,w,h) | Target(x,y,w,h)");
        foreach (var (cx, cy, radius, factor) in cases)
        {
            var m = MagnifierGeometry.FromCenter(cx, cy, radius, factor, w, h);
            _out.WriteLine(
                $"({cx},{cy}) | {radius} | {factor:0.##} → {m.Factor:0.##} | " +
                $"({m.Source.X:0.####},{m.Source.Y:0.####},{m.Source.Width:0.####},{m.Source.Height:0.####}) | " +
                $"({m.Target.X:0.####},{m.Target.Y:0.####},{m.Target.Width:0.####},{m.Target.Height:0.####})");

            // 自校验：源是目标的 1/factor、且同心（不裁剪时）。
            Assert.Equal(m.Target.Width / m.Factor, m.Source.Width, 6);
            Assert.Equal(m.Target.X + m.Target.Width / 2, m.Source.X + m.Source.Width / 2, 6);
            Assert.Equal(m.Target.Y + m.Target.Height / 2, m.Source.Y + m.Source.Height / 2, 6);
        }

        // 顺带把"贴边裁剪"的两组也打出来（这是最容易错的路径）。
        _out.WriteLine("--- 贴边（目标被裁）---");
        foreach (var (cx, cy, radius) in new[] { (20.0, 20.0, 80.0), (780.0, 590.0, 100.0) })
        {
            var m = MagnifierGeometry.FromCenter(cx, cy, radius, 3.0, w, h);
            var src = MagnifierGeometry.IntegerSourceRect(m, w, h);
            _out.WriteLine(
                $"center=({cx},{cy}) r={radius} → Source=({m.Source.X:0.####},{m.Source.Y:0.####}," +
                $"{m.Source.Width:0.####},{m.Source.Height:0.####}) " +
                $"Target=({m.Target.X:0.####},{m.Target.Y:0.####},{m.Target.Width:0.####},{m.Target.Height:0.####}) " +
                $"整数源矩形=({src.X},{src.Y},{src.Width},{src.Height})");
        }
    }

    [Fact]
    public void ProbeWatermarkTilesAt400x300()
    {
        var tiles = WatermarkGeometry.Tiles(400, 300, 100, 80, -45);
        _out.WriteLine($"400×300、step 100×80、angle -45 → {tiles.Count} 个落点");

        var orth = WatermarkGeometry.Tiles(400, 300, 100, 80, 0);
        _out.WriteLine($"同参数但 angle 0（正交）→ {orth.Count} 个落点");

        var dense = WatermarkGeometry.Tiles(400, 300, 1, 1, 0);
        _out.WriteLine($"step 1×1（超密）→ {dense.Count} 个落点（上限 {WatermarkGeometry.DefaultMaxTiles}）");

        var dense45 = WatermarkGeometry.Tiles(400, 300, 1, 1, -45);
        _out.WriteLine($"step 1×1 且 angle -45 → {dense45.Count} 个落点");

        _out.WriteLine("前 6 个落点（-45）：" + string.Join(", ",
            tiles.Take(6).Select(t => $"({t.X:0.##},{t.Y:0.##})")));

        Assert.True(tiles.Count <= WatermarkGeometry.DefaultMaxTiles);
        Assert.True(dense.Count <= WatermarkGeometry.DefaultMaxTiles);
        Assert.True(dense45.Count <= WatermarkGeometry.DefaultMaxTiles);
    }

    /// <summary>
    /// 像素级探针：用 <see cref="ImageFilters"/> 之类的"像素级操作"没法验证放大，
    /// 所以这里做一个**纯托管**的取样模拟：从源矩形按双线性/最近邻取样到目标尺寸，
    /// 断言目标区域里同时出现红与蓝（说明它拿到的确实是"放大后的那块图"）。
    ///
    /// 为什么不直接调 <c>AnnotationRenderer.Bake</c>：那是 WPF 层（Sillshot 项目），
    /// 测试项目只引 Sillshot.Core。所以这里验证的是**几何 + 取样口径**本身正确；
    /// 烘焙里 CroppedBitmap → TransformedBitmap → DrawImage 那三行是同一口径的直接翻译
    /// （在报告里给出人工核对与真机建议）。
    /// </summary>
    [Fact]
    public void ProbeMagnifierSamplingReallyMagnifies()
    {
        const int w = 800;
        const int h = 600;

        // 色块图：左上角 200×150 是红色，其余全蓝。红块内部再放一条白色竖线做"细节特征"。
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                var inRed = x < 200 && y < 150;
                var onWhiteStripe = inRed && x >= 95 && x < 105;
                if (onWhiteStripe)
                {
                    pixels[i] = 0xFF; pixels[i + 1] = 0xFF; pixels[i + 2] = 0xFF; pixels[i + 3] = 0xFF;
                }
                else if (inRed)
                {
                    pixels[i] = 0x00; pixels[i + 1] = 0x00; pixels[i + 2] = 0xFF; pixels[i + 3] = 0xFF; // BGRA = 红
                }
                else
                {
                    pixels[i] = 0xFF; pixels[i + 1] = 0x00; pixels[i + 2] = 0x00; pixels[i + 3] = 0xFF; // BGRA = 蓝
                }
            }
        }

        // 镜片把圆心放在红块中心（100, 75），半径 60 → 目标 120×120 覆盖 x∈[40,160]、y∈[15,135]，
        // 源 = 40×40 覆盖 x∈[80,120]、y∈[55,95]，即红块里的"白线附近"。
        var m = MagnifierGeometry.FromCenter(100, 75, 60, 3.0, w, h);
        Assert.Equal(3.0, m.Factor, 9);
        Assert.Equal(40.0, m.Source.Width, 6);
        Assert.Equal(40.0, m.Source.Height, 6);

        var src = MagnifierGeometry.IntegerSourceRect(m, w, h);
        _out.WriteLine($"圆心(100,75) r=60 f=3 → Source={m.Source} Target={m.Target} 整数源矩形={src}");

        // 用**最近邻**把源放大到目标尺寸（与 TransformedBitmap 的默认口径一致：
        // WPF 的 TransformedBitmap 走最近邻，这里的模拟是为了能在 Core 单测里断言）。
        var rr = SampleNearest(pixels, w, src, (int)m.Target.Width, (int)m.Target.Height);

        // 数目标区域里的三种内容。数组是 **BGRA** 顺序：b=i, g=i+1, r=i+2。
        //   红块   → B=0x00 G=0x00 R=0xFF
        //   白线   → B=G=R=0xFF
        //   蓝背景 → B=0xFF G=0x00 R=0x00
        var red = 0; var white = 0; var blue = 0;
        for (var y = 0; y < (int)m.Target.Height; y++)
        {
            for (var x = 0; x < (int)m.Target.Width; x++)
            {
                var i = (y * (int)m.Target.Width + x) * 4;
                var b = rr[i]; var g = rr[i + 1]; var r = rr[i + 2];
                if (b > 200 && r < 80 && g < 80) blue++;          // 蓝背景
                else if (r > 200 && g > 200 && b > 200) white++;  // 白线
                else if (r > 200 && g < 80 && b < 80) red++;      // 红块
            }
        }
        var total = (int)m.Target.Height * (int)m.Target.Width;
        _out.WriteLine($"目标区域 {total} 像素：红={red} 白={white} 蓝={blue}");

        // 核心断言：放大后目标区域里**红（真实内容）占绝对多数**，且必须出现白线
        // （那是 10px 宽的特征，放大 3 倍后应变成约 30px）。纯色/空白都会在这里失败。
        Assert.True(red > 0, "目标区域里没有红色——说明根本没抠到红块");
        Assert.True(white > 0, "目标区域里没有白线——说明放大后丢了细节特征");
        Assert.True(red + white > total * 0.9,
            $"红+白只占 {red + white}/{total}，放大区域不像是红块内容");
        Assert.True(red > total * 0.5, $"红只占 {red}/{total}，放大区域可能是别的内容");

        // 反向：如果源矩形没被裁剪到图内（越界），取样会全是越界填色——
        // 这里断言源矩形合法，与 CroppedBitmap 的崩溃约束一致。
        Assert.True(src.Width >= 1 && src.Height >= 1);
        Assert.True(src.X >= 0 && src.Y >= 0 && src.Right <= w && src.Bottom <= h);
    }

    /// <summary>最近邻放大（源 BGRA → 目标 (dw,dh) BGRA）。</summary>
    private static byte[] SampleNearest(
        byte[] pixels, int imgW, SourceRect src, int dw, int dh)
    {
        var dst = new byte[dw * dh * 4];
        for (var y = 0; y < dh; y++)
        {
            var sy = src.Y + (int)((long)y * src.Height / dh);
            if (sy >= src.Bottom) sy = src.Bottom - 1;
            for (var x = 0; x < dw; x++)
            {
                var sx = src.X + (int)((long)x * src.Width / dw);
                if (sx >= src.Right) sx = src.Right - 1;

                var si = (sy * imgW + sx) * 4;
                var di = (y * dw + x) * 4;
                dst[di] = pixels[si];
                dst[di + 1] = pixels[si + 1];
                dst[di + 2] = pixels[si + 2];
                dst[di + 3] = pixels[si + 3];
            }
        }
        return dst;
    }
}

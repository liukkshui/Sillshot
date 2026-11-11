using Hangline.Core;
using Xunit;

/// <summary>
/// 马赛克取色器（v0.5.1）。
///
/// 这是「预览与烘焙一致」的关键：两边都调这里取平均色，
/// 所以拖动时看到的马赛克 = 松手后的结果。
/// </summary>
public class MosaicSamplerTests
{
    /// <summary>造一张纯色 BGRA 图。</summary>
    private static byte[] Solid(int w, int h, byte b, byte g, byte r, byte a = 255)
    {
        var buf = new byte[w * h * 4];
        for (var i = 0; i < w * h; i++)
        {
            buf[i * 4] = b;
            buf[i * 4 + 1] = g;
            buf[i * 4 + 2] = r;
            buf[i * 4 + 3] = a;
        }
        return buf;
    }

    [Fact]
    public void 纯色图取平均等于该色()
    {
        var buf = Solid(10, 10, 0x40, 0x80, 0xC0);

        var c = MosaicSampler.AverageColor(buf, 10, 10, 0, 0, 10, 10);

        Assert.NotNull(c);
        Assert.Equal(0x40, c!.Value.B);
        Assert.Equal(0x80, c.Value.G);
        Assert.Equal(0xC0, c.Value.R);
        Assert.Equal(255, c.Value.A);
    }

    [Fact]
    public void 黑白各半取中间值()
    {
        // 左半黑、右半白
        var buf = new byte[10 * 10 * 4];
        for (var y = 0; y < 10; y++)
        {
            for (var x = 0; x < 10; x++)
            {
                var i = (y * 10 + x) * 4;
                var v = (byte)(x < 5 ? 0 : 255);
                buf[i] = v;
                buf[i + 1] = v;
                buf[i + 2] = v;
                buf[i + 3] = 255;
            }
        }

        var c = MosaicSampler.AverageColor(buf, 10, 10, 0, 0, 10, 10);

        Assert.NotNull(c);
        // 各占一半，平均约 127
        Assert.InRange(c!.Value.B, 126, 128);
    }

    [Fact]
    public void 越界部分被裁掉()
    {
        var buf = Solid(10, 10, 100, 100, 100);

        // 请求 (5,5) 开始 100x100，实际只覆盖 5..10
        var c = MosaicSampler.AverageColor(buf, 10, 10, 5, 5, 100, 100);

        Assert.NotNull(c);
        Assert.Equal(100, c!.Value.B);
    }

    [Fact]
    public void 完全在图像外返回null()
    {
        var buf = Solid(10, 10, 100, 100, 100);

        Assert.Null(MosaicSampler.AverageColor(buf, 10, 10, 20, 20, 5, 5));
        Assert.Null(MosaicSampler.AverageColor(buf, 10, 10, -10, -10, 5, 5));
    }

    [Fact]
    public void 宽高非正返回null()
    {
        var buf = Solid(10, 10, 100, 100, 100);

        Assert.Null(MosaicSampler.AverageColor(buf, 10, 10, 0, 0, 0, 5));
        Assert.Null(MosaicSampler.AverageColor(buf, 10, 10, 0, 0, 5, 0));
        Assert.Null(MosaicSampler.AverageColor(buf, 10, 10, 0, 0, -1, 5));
    }

    [Fact]
    public void 退化输入不崩()
    {
        Assert.Null(MosaicSampler.AverageColor(null!, 10, 10, 0, 0, 5, 5));
        Assert.Null(MosaicSampler.AverageColor(Array.Empty<byte>(), 10, 10, 0, 0, 5, 5));
        Assert.Null(MosaicSampler.AverageColor(new byte[4], 0, 0, 0, 0, 5, 5));
        Assert.Null(MosaicSampler.AverageColor(new byte[4], -1, -1, 0, 0, 5, 5));
    }

    [Fact]
    public void 缓冲区小于声明尺寸时返回null()
    {
        // 声明 100x100 但只给 4 字节
        Assert.Null(MosaicSampler.AverageColor(new byte[4], 100, 100, 0, 0, 10, 10));
    }

    [Fact]
    public void Alpha通道参与平均()
    {
        // 一半全透明、一半不透明
        var buf = new byte[10 * 4 * 4];
        for (var i = 0; i < 10 * 4; i++)
        {
            var alpha = (byte)(i % 2 == 0 ? 0 : 255);
            buf[i * 4] = 50;
            buf[i * 4 + 1] = 50;
            buf[i * 4 + 2] = 50;
            buf[i * 4 + 3] = alpha;
        }

        var c = MosaicSampler.AverageColor(buf, 10, 4, 0, 0, 10, 4);

        Assert.NotNull(c);
        // 各占一半，平均约 127
        Assert.InRange(c!.Value.A, 120, 135);
    }

    [Fact]
    public void 单像素采样等于自身()
    {
        var buf = new byte[] { 11, 22, 33, 44 };

        var c = MosaicSampler.AverageColor(buf, 1, 1, 0, 0, 1, 1);

        Assert.NotNull(c);
        Assert.Equal(11, c!.Value.B);
        Assert.Equal(22, c.Value.G);
        Assert.Equal(33, c.Value.R);
        Assert.Equal(44, c.Value.A);
    }

    // ---------------- v0.5.1 新增：裁剪后落点（预览与烘焙共用的关键） ----------------

    [Fact]
    public void 交集完全在图内时原样返回()
    {
        var ok = MosaicSampler.TryIntersect(100, 100, 10, 20, 30, 40, out var area);

        Assert.True(ok);
        Assert.Equal(10, area.X);
        Assert.Equal(20, area.Y);
        Assert.Equal(30, area.Width);
        Assert.Equal(40, area.Height);
    }

    [Fact]
    public void 交集在右边缘被裁掉()
    {
        // 请求 x=90 宽 20：图宽 100，只能拿到 90..100 这 10 像素
        var ok = MosaicSampler.TryIntersect(100, 100, 90, 0, 20, 10, out var area);

        Assert.True(ok);
        Assert.Equal(90, area.X);
        Assert.Equal(10, area.Width);
    }

    [Fact]
    public void 交集在左边缘被裁掉且原点右移()
    {
        // 请求 x=-5 宽 15：实际拿到 0..10，**原点必须是 0 而不是 -5**
        // ——预览按这个原点定位，否则会把原图铺到图外。
        var ok = MosaicSampler.TryIntersect(100, 100, -5, 0, 15, 10, out var area);

        Assert.True(ok);
        Assert.Equal(0, area.X);
        Assert.Equal(10, area.Width);
    }

    [Fact]
    public void 交集四边都越界时夹到整图()
    {
        var ok = MosaicSampler.TryIntersect(100, 50, -20, -20, 500, 500, out var area);

        Assert.True(ok);
        Assert.Equal(0, area.X);
        Assert.Equal(0, area.Y);
        Assert.Equal(100, area.Width);
        Assert.Equal(50, area.Height);
    }

    [Fact]
    public void 交集完全越界返回false()
    {
        Assert.False(MosaicSampler.TryIntersect(100, 100, 200, 200, 10, 10, out _));
        Assert.False(MosaicSampler.TryIntersect(100, 100, -50, 0, 10, 10, out _));
        // 贴着右边缘但宽度为 0：仍然算空
        Assert.False(MosaicSampler.TryIntersect(100, 100, 100, 0, 10, 10, out _));
    }

    [Fact]
    public void 交集尺寸非正返回false()
    {
        Assert.False(MosaicSampler.TryIntersect(100, 100, 0, 0, 0, 10, out _));
        Assert.False(MosaicSampler.TryIntersect(100, 100, 0, 0, 10, 0, out _));
        Assert.False(MosaicSampler.TryIntersect(0, 0, 0, 0, 10, 10, out _));
    }

    // ---------------- v0.5.1 新增：块采样（预览需要落点 + 平均色） ----------------

    [Fact]
    public void 块采样返回裁剪后落点与平均色()
    {
        var buf = Solid(50, 50, 0x10, 0x20, 0x30);

        var ok = MosaicSampler.TrySampleTile(
            buf, 50, 50, new MosaicTile(45, 45, 10, 10), out var area, out var color);

        Assert.True(ok);
        // 只覆盖 45..50 这 5×5
        Assert.Equal(45, area.X);
        Assert.Equal(5, area.Width);
        Assert.Equal(5, area.Height);
        Assert.Equal(0x10, color.B);
        Assert.Equal(0x20, color.G);
        Assert.Equal(0x30, color.R);
    }

    [Fact]
    public void 块完全在图外时采样失败()
    {
        var buf = Solid(10, 10, 100, 100, 100);

        var ok = MosaicSampler.TrySampleTile(
            buf, 10, 10, new MosaicTile(50, 50, 10, 10), out _, out _);

        Assert.False(ok);
    }

    /// <summary>
    /// **预览与烘焙一致的关键不变量**：同一块用 TrySampleTile 拿到的平均色，
    /// 必须等于把这块裁出来再对整块求平均的结果。
    ///
    /// 这条守的是"预览画什么色、烘焙就填什么色"——两边都走 TrySampleTile，
    /// 只要它自身在"先裁再平均"和"直接平均"之间不一致，两块就会差几级灰。
    /// </summary>
    [Fact]
    public void 块采样与裁剪后求平均一致()
    {
        // 造一张有渐变的图，避免纯色掩盖取整误差
        const int W = 40, H = 40;
        var buf = new byte[W * H * 4];
        for (var y = 0; y < H; y++)
        {
            for (var x = 0; x < W; x++)
            {
                var i = (y * W + x) * 4;
                buf[i] = (byte)(x * 6 % 256);
                buf[i + 1] = (byte)(y * 6 % 256);
                buf[i + 2] = (byte)((x + y) * 3 % 256);
                buf[i + 3] = 255;
            }
        }

        var tile = new MosaicTile(35, 35, 10, 10);   // 跨右/下边缘
        Assert.True(MosaicSampler.TrySampleTile(buf, W, H, tile, out var area, out var color));

        // 用裁剪后的矩形再求一次平均，必须与块采样一致
        var again = MosaicSampler.AverageColor(
            buf, W, H, (int)area.X, (int)area.Y, (int)area.Width, (int)area.Height);

        Assert.NotNull(again);
        Assert.Equal(color.B, again!.Value.B);
        Assert.Equal(color.G, again.Value.G);
        Assert.Equal(color.R, again.Value.R);
        Assert.Equal(color.A, again.Value.A);
    }

    [Fact]
    public void 块采样边界与求平均边界一致()
    {
        // 越界块：TrySampleTile 的落点必须与 AverageColor 的裁剪口径完全一致，
        // 否则预览会画一块、烘焙改另一块。
        var buf = Solid(30, 30, 7, 8, 9);

        Assert.True(MosaicSampler.TrySampleTile(
            buf, 30, 30, new MosaicTile(-5, -5, 10, 10), out var area, out _));

        Assert.Equal(0, area.X);
        Assert.Equal(0, area.Y);
        Assert.Equal(5, area.Width);
        Assert.Equal(5, area.Height);
    }

    // ---------------- v0.5.1 新增：裁剪（橡皮擦预览要露出原图） ----------------

    [Fact]
    public void 裁剪出来的像素与原图对应区域逐字节相同()
    {
        const int W = 8, H = 8;
        var buf = new byte[W * H * 4];
        for (var i = 0; i < W * H; i++)
        {
            buf[i * 4] = (byte)i;
            buf[i * 4 + 1] = (byte)(i * 2);
            buf[i * 4 + 2] = (byte)(i * 3);
            buf[i * 4 + 3] = 255;
        }

        var crop = MosaicSampler.Crop(buf, W, H, 2, 3, 4, 2);

        Assert.False(crop.IsEmpty);
        Assert.Equal(2, crop.X);
        Assert.Equal(3, crop.Y);
        Assert.Equal(4, crop.Width);
        Assert.Equal(2, crop.Height);

        // 逐行逐像素核对：擦除预览用的就是这份字节，错一位就会"露出别人的像素"
        for (var y = 0; y < crop.Height; y++)
        {
            for (var x = 0; x < crop.Width; x++)
            {
                var src = ((crop.Y + y) * W + (crop.X + x)) * 4;
                var dst = (y * crop.Width + x) * 4;
                for (var c = 0; c < 4; c++)
                {
                    Assert.Equal(buf[src + c], crop.Pixels[dst + c]);
                }
            }
        }
    }

    [Fact]
    public void 裁剪越界时被夹进图像()
    {
        var buf = Solid(10, 10, 1, 2, 3);

        var crop = MosaicSampler.Crop(buf, 10, 10, -20, -20, 500, 500);

        Assert.False(crop.IsEmpty);
        Assert.Equal(0, crop.X);
        Assert.Equal(0, crop.Y);
        Assert.Equal(10, crop.Width);
        Assert.Equal(10, crop.Height);
        Assert.Equal(10 * 10 * 4, crop.Pixels.Length);
    }

    [Fact]
    public void 裁剪完全越界时是空结果()
    {
        var buf = Solid(10, 10, 1, 2, 3);

        var crop = MosaicSampler.Crop(buf, 10, 10, 100, 100, 10, 10);

        Assert.True(crop.IsEmpty);
        Assert.Empty(crop.Pixels);
    }

    [Fact]
    public void 裁剪退化输入不崩()
    {
        Assert.True(MosaicSampler.Crop(null!, 10, 10, 0, 0, 5, 5).IsEmpty);
        Assert.True(MosaicSampler.Crop(new byte[4], 10, 10, 0, 0, 5, 5).IsEmpty);
        Assert.True(MosaicSampler.Crop(new byte[4], 0, 0, 0, 0, 5, 5).IsEmpty);
        Assert.True(MosaicSampler.Crop(new byte[4], 10, 10, 0, 0, 0, 0).IsEmpty);
    }
}

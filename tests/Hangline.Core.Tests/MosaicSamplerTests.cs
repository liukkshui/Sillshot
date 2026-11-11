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
}

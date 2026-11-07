using Sillshot.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 横带采样（<see cref="BandProbe"/>）的纯算法单测：全部用合成字节数组，不碰屏幕。
/// </summary>
public class BandProbeTests
{
    /// <summary>造一条长度为 <paramref name="n"/>、每点灰度由 <paramref name="f"/> 决定的 profile。</summary>
    private static byte[] Profile(int n, Func<int, int> f)
    {
        var p = new byte[n];
        for (var i = 0; i < n; i++) p[i] = (byte)f(i);
        return p;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(-7)]
    public void CorrelateFindsKnownShift(int dy)
    {
        var prev = new byte[64];
        for (var i = 0; i < 64; i++) prev[i] = (byte)((i * 7) % 251);

        var cur = new byte[64];
        for (var i = 0; i < 64; i++)
        {
            var src = i - dy;
            cur[i] = src >= 0 && src < 64 ? prev[src] : (byte)128;
        }

        var got = BandProbe.Correlate(prev, cur, 16);
        Assert.InRange(got, dy - 1, dy + 1);
    }

    [Fact]
    public void GrayProfileAveragesRows()
    {
        // 宽 4、高 2 的纯色图，bandTop=0，bandHeight=2 → profile 两行都应是该灰度
        var w = 4; var h = 2;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < bgra.Length; i += 4)
        {
            bgra[i] = 100; bgra[i + 1] = 100; bgra[i + 2] = 100; bgra[i + 3] = 255;
        }

        var profile = new byte[h];
        BandProbe.GrayProfile(bgra, w, h, 0, h, profile);

        Assert.All(profile, v => Assert.InRange(v, 99, 101));   // BT.601 加权后仍约等于 100
    }

    [Fact]
    public void GrayProfilePicksTheRequestedBand()
    {
        // 4 行灰度 10 / 60 / 120 / 200，只取第 1、2 行（bandTop=1，bandHeight=2）
        var w = 3; var h = 4;
        var rows = new[] { 10, 60, 120, 200 };
        var bgra = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = (y * w + x) * 4;
                bgra[i] = (byte)rows[y];
                bgra[i + 1] = (byte)rows[y];
                bgra[i + 2] = (byte)rows[y];
                bgra[i + 3] = 255;
            }
        }

        var profile = new byte[2];
        BandProbe.GrayProfile(bgra, w, h, 1, 2, profile);

        Assert.Equal(60, profile[0]);
        Assert.Equal(120, profile[1]);
    }

    [Fact]
    public void GrayProfileIsWeightedTowardGreen()
    {
        // 纯绿(0,255,0) 的 BT.601 亮度约 149.7，纯红(255,0,0) 约 76.2，纯蓝约 29.1
        var w = 1; var h = 1;
        var green = new byte[] { 0, 255, 0, 255 };   // BGRA
        var profile = new byte[1];

        BandProbe.GrayProfile(green, w, h, 0, 1, profile);
        Assert.Equal(149, profile[0]);
    }

    [Fact]
    public void GrayProfileThrowsWhenBandIsOutsideTheFrame()
    {
        var bgra = new byte[4 * 4 * 4];
        var profile = new byte[2];

        // 横带越出帧底：这是调用方算错了，必须立刻炸，不能静默产出假数据
        Assert.Throws<ArgumentOutOfRangeException>(
            () => BandProbe.GrayProfile(bgra, 4, 4, 3, 2, profile));

        // 目标 profile 装不下横带
        Assert.Throws<ArgumentOutOfRangeException>(
            () => BandProbe.GrayProfile(bgra, 4, 4, 0, 4, profile));

        // 宽高非法
        Assert.Throws<ArgumentOutOfRangeException>(
            () => BandProbe.GrayProfile(bgra, 0, 4, 0, 2, profile));
    }

    [Fact]
    public void CorrelateFlatProfileReturnsZero()
    {
        // 一片纯色（比如空白文档）：任何位移的 SAD 都是 0，必须选“没动”
        var prev = Profile(64, _ => 128);
        var cur = Profile(64, _ => 128);

        Assert.Equal(0, BandProbe.Correlate(prev, cur, 16));
    }

    [Fact]
    public void CorrelateKeepsResultInsideMaxShift()
    {
        // 真实位移 20 行，但只允许搜 ±8：不能返回 20（越界），只能返回区间内最好的解
        var prev = Profile(64, i => (i * 7) % 251);
        var cur = Profile(64, i => prev[Math.Clamp(i - 20, 0, 63)]);

        var got = BandProbe.Correlate(prev, cur, 8);
        Assert.InRange(got, -8, 8);
    }

    [Fact]
    public void CorrelateZeroShiftIsExactForIdenticalProfiles()
    {
        var prev = Profile(64, i => (i * 13) % 251);
        var cur = Profile(64, i => prev[i]);

        Assert.Equal(0, BandProbe.Correlate(prev, cur, 16));
    }

    [Fact]
    public void CorrelateRejectsInvalidArguments()
    {
        var p = new byte[16];
        Assert.Throws<ArgumentException>(() => BandProbe.Correlate(p, [], 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => BandProbe.Correlate(p, p, -1));
    }

    [Fact]
    public void CorrelateDirectionMatchesTheDocumentedConvention()
    {
        // 约定：返回 d 满足 cur[y] ≈ prev[y - d]。
        // 画面内容整体下移（用户往回滚）→ d 为正；内容上移（用户向下滚）→ d 为负。
        var prev = Profile(64, i => (i * 7) % 251);

        var movedDown = Profile(64, i => prev[Math.Max(0, i - 9)]);
        Assert.InRange(BandProbe.Correlate(prev, movedDown, 16), 8, 10);

        var movedUp = Profile(64, i => i + 9 < 64 ? prev[i + 9] : prev[63]);
        Assert.InRange(BandProbe.Correlate(prev, movedUp, 16), -10, -8);
    }
}

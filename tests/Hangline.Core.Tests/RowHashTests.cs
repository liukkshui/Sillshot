using Hangline.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 行哈希 + LCS 匹配的单测（v0.4.0，算法照 jietuba 的 longstitch）。
/// 全部用合成字节数组，不碰屏幕、不碰 Win32。
/// </summary>
public class RowHashTests
{
    /// <summary>造一幅 W×H 的 BGRA 图，灰度由 <paramref name="tone"/> 按 (x,y) 决定。</summary>
    private static byte[] Frame(int w, int h, Func<int, int, int> tone)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var v = tone(x, y);
                var i = (y * w + x) * 4;
                b[i] = (byte)v;
                b[i + 1] = (byte)v;
                b[i + 2] = (byte)v;
                b[i + 3] = 255;
            }
        }
        return b;
    }

    /// <summary>整行同色的便捷版。</summary>
    private static byte[] FlatRow(int w, int tone) => Frame(w, 1, (_, _) => tone);

    [Fact]
    public void ToneHashIgnoresSmallNoise()
    {
        // 均值归并到 8 的倍数：±3 级的抓帧噪声不该改变哈希（这是抗噪的关键）。
        var a = FlatRow(16, 100);
        var b = FlatRow(16, 103);

        Assert.Equal(RowHash.RowToneHash(a, 16), RowHash.RowToneHash(b, 16));
    }

    [Fact]
    public void ToneHashSeparatesClearlyDifferentRows()
    {
        var a = FlatRow(16, 100);
        var b = FlatRow(16, 140);

        Assert.NotEqual(RowHash.RowToneHash(a, 16), RowHash.RowToneHash(b, 16));
    }

    [Fact]
    public void ToneHashRespectsIgnoredRightColumns()
    {
        // 右侧 8 列是滚动条（一直在变），忽略后哈希应保持不变。
        var baseRow = FlatRow(32, 120);
        var withScrollbar = Frame(32, 1, (x, _) => x >= 24 ? 40 : 120);

        var hBase = RowHash.RowToneHash(baseRow, 24);
        var hBar = RowHash.RowToneHash(withScrollbar, 24);

        Assert.Equal(hBase, hBar);
    }

    [Fact]
    public void FingerprintDistinguishesRowsWithSameAverage()
    {
        // 两行墨点数量一样、只是位置不同：均值哈希相同，逐像素指纹必须不同。
        var sameAverage = Frame(64, 1, (x, _) => x < 32 ? 0 : 255);
        var shifted = Frame(64, 1, (x, _) => x < 16 || (x >= 32 && x < 48) ? 0 : 255);

        // 只统计中间 48 列，两行的黑点数量才会恰好相同
        Assert.Equal(RowHash.RowToneHash(sameAverage, 48), RowHash.RowToneHash(shifted, 48));

        Assert.NotEqual(RowHash.RowFingerprint(sameAverage, 48), RowHash.RowFingerprint(shifted, 48));
    }

    [Fact]
    public void FingerprintIsStableForIdenticalRows()
    {
        var row = Frame(32, 1, (x, _) => x * 7 % 251);
        Assert.Equal(RowHash.RowFingerprint(row, 32), RowHash.RowFingerprint(row, 32));
    }

    [Fact]
    public void ComputeRowToneHashesMatchesPerRowCalls()
    {
        var w = 16;
        var h = 20;
        var bgra = Frame(w, h, (_, y) => y * 10);

        var all = RowHash.ComputeRowToneHashes(bgra, w, 0, h, 0);
        Assert.Equal(h, all.Length);

        var stride = w * 4;
        for (var y = 0; y < h; y++)
        {
            var row = new ReadOnlySpan<byte>(bgra, y * stride, stride);
            Assert.Equal(RowHash.RowToneHash(row, w), all[y]);
        }
    }

    [Fact]
    public void ComputeRowHashesHandlesOutOfRangeGracefully()
    {
        var bgra = Frame(16, 10, (_, _) => 50);
        Assert.Empty(RowHash.ComputeRowToneHashes(bgra, 16, 20, 30, 0));
        Assert.Equal(10, RowHash.ComputeRowToneHashes(bgra, 16, -5, 99, 0).Length);
    }
}

/// <summary>LCS 匹配的单测。</summary>
public class RowSequenceMatchTests
{
    /// <summary>造一条不会重复的哈希序列（大质数伪随机，避免别名）。</summary>
    private static ulong[] Sequence(int start, int count)
    {
        var s = new ulong[count];
        for (var i = 0; i < count; i++)
        {
            s[i] = ((ulong)(start + i) * 2654435761UL) + 17UL;
        }
        return s;
    }

    [Fact]
    public void FindsExactOverlap()
    {
        // img1 = 0..99，img2 = 40..139，重叠 = 40..99 共 60 行
        var img1 = Sequence(0, 100);
        var img2 = Sequence(40, 100);

        var run = RowSequenceMatch.FindLongestCommonRun(img1, img2, 0.01);

        Assert.Equal(40, run.Start1);
        Assert.Equal(0, run.Start2);
        Assert.Equal(60, run.Length);
    }

    [Fact]
    public void FindsOverlapAtVariousShifts()
    {
        foreach (var shift in new[] { 10, 30, 50, 70 })
        {
            var img1 = Sequence(0, 100);
            var img2 = Sequence(shift, 100);

            var run = RowSequenceMatch.FindLongestCommonRun(img1, img2, 0.01);

            Assert.Equal(shift, run.Start1);
            Assert.Equal(0, run.Start2);
            Assert.Equal(100 - shift, run.Length);
        }
    }

    [Fact]
    public void ReturnsNoOverlapWhenSequencesDisagree()
    {
        var run = RowSequenceMatch.FindLongestCommonRun(Sequence(0, 100), Sequence(1000, 100), 0.01);
        Assert.Equal(-1, run.Start1);
        Assert.Equal(0, run.Length);
    }

    [Fact]
    public void RespectsMinRatio()
    {
        var img1 = Sequence(0, 100);
        var img2 = Sequence(95, 100);

        Assert.Equal(0, RowSequenceMatch.FindLongestCommonRun(img1, img2, 0.20).Length);
        Assert.Equal(5, RowSequenceMatch.FindLongestCommonRun(img1, img2, 0.01).Length);
    }

    [Fact]
    public void EmptySequencesAreSafe()
    {
        Assert.Equal(0, RowSequenceMatch.FindLongestCommonRun(
            Array.Empty<ulong>(), Sequence(0, 10), 0.01).Length);
        Assert.Empty(RowSequenceMatch.FindTopCommonRuns(
            Array.Empty<ulong>(), Sequence(0, 10), 0.01, 5));
    }

    [Fact]
    public void TopRunsReturnsMultipleCandidates()
    {
        // img1 里有两块独立区域都能与 img2 匹配（模拟"页面里有重复内容"）
        var img2 = Sequence(0, 30);
        var img1 = new ulong[200];
        for (var i = 0; i < 200; i++) img1[i] = 999_999UL + (ulong)i;
        for (var i = 0; i < 30; i++) img1[10 + i] = img2[i];
        for (var i = 0; i < 30; i++) img1[150 + i] = img2[i];

        var runs = RowSequenceMatch.FindTopCommonRuns(img1, img2, 0.01, 5);

        Assert.True(runs.Count >= 2, $"应找到多个候选，实际 {runs.Count}");
        Assert.All(runs, r => Assert.Equal(30, r.Length));
    }

    [Fact]
    public void TopRunsSortedByLengthDescending()
    {
        var img2 = Sequence(0, 40);
        var img1 = new ulong[300];
        for (var i = 0; i < 300; i++) img1[i] = 888_888UL + (ulong)i;
        for (var i = 0; i < 40; i++) img1[20 + i] = img2[i];
        for (var i = 0; i < 20; i++) img1[200 + i] = img2[i];

        var runs = RowSequenceMatch.FindTopCommonRuns(img1, img2, 0.01, 5);

        Assert.True(runs.Count >= 2);
        Assert.Equal(40, runs[0].Length);
        Assert.Equal(20, runs[1].Length);
    }

    [Fact]
    public void TopRunsRespectsTopK()
    {
        var img2 = Sequence(0, 20);
        var img1 = new ulong[400];
        for (var i = 0; i < 400; i++) img1[i] = 777_777UL + (ulong)i;
        for (var k = 0; k < 5; k++)
        {
            for (var i = 0; i < 20; i++) img1[k * 70 + i] = img2[i];
        }

        Assert.Equal(2, RowSequenceMatch.FindTopCommonRuns(img1, img2, 0.01, 2).Count);
    }
}

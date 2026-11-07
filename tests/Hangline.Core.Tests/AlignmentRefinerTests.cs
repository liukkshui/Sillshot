using Hangline.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 对齐细化器的单测（Task S / Phase A）。
/// 全部用合成帧，不碰屏幕；帧生成方式与 <c>StitcherTests.Frame</c> 完全同款，
/// 这样验证出的 dy 方向才能在真实拼接路径上成立。
/// </summary>
public class AlignmentRefinerTests
{
    /// <summary>
    /// 造一帧 W×H，每行一个不重复的灰度（行号哈希），并带横向结构。
    /// <paramref name="startRow"/> 表示这个视口看到的是完整内容的第几行开始。
    /// </summary>
    private static byte[] Frame(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var tone = (byte)(RowTone(startRow + y) ^ (byte)((x * 37 + (startRow + y) * 11) % 251));
                var i = (y * w + x) * 4;
                b[i] = tone;
                b[i + 1] = tone;
                b[i + 2] = tone;
                b[i + 3] = 255;
            }
        }
        return b;
    }

    private static byte RowTone(int y)
    {
        unchecked
        {
            var u = (uint)y * 2654435761u;
            u ^= u >> 15;
            u *= 2246822519u;
            u ^= u >> 13;
            return (byte)(u >> 24);
        }
    }

    /// <summary>完全无关的随机噪声帧（块哈希/行哈希都不可能对上）。</summary>
    private static byte[] Noise(int w, int h, int seed)
    {
        var b = new byte[w * h * 4];
        var rnd = new Random(seed);
        for (var i = 0; i < b.Length; i++) b[i] = (byte)rnd.Next(256);
        for (var i = 3; i < b.Length; i += 4) b[i] = 255;
        return b;
    }

    [Fact]
    public void FindsExactOffsetWhenGuessIsOffByOne()
    {
        // 真实 dy=100（prev[y] == cur[y-100]），粗定位只给了 99。
        var prev = Frame(200, 400, 0);
        var cur = Frame(200, 400, 100);

        var r = AlignmentRefiner.Refine(prev, cur, 200, 12, 99);

        Assert.Equal(100, r.Dy);
        Assert.True(r.Error < 1.0, $"合成帧应当完全对齐，误差却 {r.Error}");
    }

    [Fact]
    public void KeepsGuessWhenAllCandidatesAreBad()
    {
        // 新帧是完全无关的噪声：所有候选的误差都很大 → 宁可不动，也不瞎挪。
        var prev = Frame(200, 400, 0);
        var alien = Noise(200, 400, 3);

        var r = AlignmentRefiner.Refine(prev, alien, 200, 12, 100);

        Assert.Equal(100, r.Dy);
        Assert.True(r.Error > 12.0, $"无关内容不该给出低误差，实际 {r.Error}");
    }

    [Fact]
    public void SearchIsClampedAtFrameEdges()
    {
        // guess 贴近帧顶时，搜索窗口会探到负位移：不能越界、不能抛。
        var prev = Frame(200, 400, 0);
        var cur = Frame(200, 400, 0);   // 真实 dy = 0

        var r = AlignmentRefiner.Refine(prev, cur, 200, 12, 1, searchRows: 5);

        Assert.Equal(0, r.Dy);          // 负位移候选必须被正确处理，最终仍找到 0
        Assert.True(r.Error < 1.0);
    }

    [Fact]
    public void IgnoresRightScrollbar()
    {
        // 右侧 6% 是滚动条，每帧都不同；忽略它之后仍应找到正确的 dy。
        var w = 200;
        var bar = (int)(w * 0.06);

        byte[] WithBar(int startRow, int tone)
        {
            var f = Frame(w, 400, startRow);
            for (var y = 0; y < 400; y++)
            {
                for (var x = w - bar; x < w; x++)
                {
                    var i = (y * w + x) * 4;
                    f[i] = (byte)tone;
                    f[i + 1] = (byte)tone;
                    f[i + 2] = (byte)tone;
                }
            }
            return f;
        }

        var prev = WithBar(0, 10);
        var cur = WithBar(100, 240);

        var r = AlignmentRefiner.Refine(prev, cur, w, bar, 99);

        Assert.Equal(100, r.Dy);
        Assert.True(r.Error < 1.0, $"滚动条必须被排除，误差却 {r.Error}");
    }

    [Fact]
    public void RowStepOneIsMorePrecise()
    {
        // 对齐精度下限就是整数行：rowStep=1 与 4 必须给出同一个 dy。
        var prev = Frame(200, 400, 0);
        var cur = Frame(200, 400, 100);

        var coarse = AlignmentRefiner.Refine(prev, cur, 200, 12, 98, rowStep: 4);
        var fine = AlignmentRefiner.Refine(prev, cur, 200, 12, 98, rowStep: 1);

        Assert.Equal(100, coarse.Dy);
        Assert.Equal(100, fine.Dy);
        // 抽得更密只会让误差更小或持平，不应该更差。
        Assert.True(fine.Error <= coarse.Error);
    }

    [Fact]
    public void IdenticalFramesGiveZeroOffset()
    {
        // 同一帧 → dy=0 且误差为 0。惯性先验/“没动”判定都依赖这个行为。
        var prev = Frame(200, 400, 0);

        var r = AlignmentRefiner.Refine(prev, Frame(200, 400, 0), 200, 12, 0);

        Assert.Equal(0, r.Dy);
        Assert.True(r.Error < 1.0);
    }
}

using Sillshot.Core.ScrollCapture;
using Xunit;

/// <summary>
/// 兜底通道与惯性先验的单测（Task S / Phase C）。
///
/// 这里的每一条都在守同一个底线：**拼不上就明确说拼不上，绝不硬拼**。
/// </summary>
public class StitcherFallbackTests
{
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

    /// <summary>正常帧：每行唯一灰度 + 横向结构（与 StitcherTests.Frame 同款）。</summary>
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

    /// <summary>
    /// 「主通道判不出、块通道判得出」的帧对：
    /// 行内容本身是干净的（块哈希逐块一致），但新帧被叠加了**横向 2px 交替 ±amp 的伪影**。
    /// 关键性质：周期 2 同时整除块子块宽度 8 与像素抽样步长 16，
    /// 所以 2px 交替既**不改块均值**（块哈希照常匹配），
    /// 又让**每个像素抽样点都差整整 amp**（主通道的像素校验必然否掉）。
    /// 这是真实存在的场景（局部重绘、半透明遮罩、LCD 子像素渲染差异）。
    /// </summary>
    private static byte[] WithArtifact(byte[] f, int w, int h, int amp)
    {
        var b = (byte[])f.Clone();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var d = (x % 2 == 0) ? amp : -amp;
                var i = (y * w + x) * 4;
                var v = (byte)Math.Clamp(b[i] + d, 0, 255);
                b[i] = v; b[i + 1] = v; b[i + 2] = v;
            }
        }
        return b;
    }

    [Fact]
    public void FallbackStitchesFrameMainPathRejects()
    {
        // 主通道因为像素校验失败而报 NoOverlap；兜底给出可信 Motion，于是拼上。
        var w = 1024;
        var h = 400;
        var shift = 64;

        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));

        var r = st.Append(WithArtifact(Frame(w, h, shift), w, h, 20));

        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.Equal(shift, r.Dy);
        Assert.Equal(h + shift, st.ContentHeight);
        Assert.Equal(shift, st.Offset);
    }

    [Fact]
    public void FallbackCanBeDisabledToRestoreV040Behavior()
    {
        // **可一键退回**：关掉开关后，这一帧必须回到 v0.4.0 的行为（NoOverlap）。
        var w = 1024;
        var h = 400;

        var st = new Stitcher(w, new ScrollCaptureOptions { EnableTileFallback = false });
        st.Append(Frame(w, h, 0));

        var r = st.Append(WithArtifact(Frame(w, h, 64), w, h, 20));

        Assert.Equal(StitchStatus.NoOverlap, r.Status);
        Assert.Equal(h, st.ContentHeight);
    }

    [Fact]
    public void UnrelatedContentStillReportsNoOverlapWithFallbackEnabled()
    {
        // **最重要的一条回归**：兜底开着也绝不能把无关内容硬拼上去。
        var st = new Stitcher(200, new ScrollCaptureOptions());
        st.Append(Frame(200, 400, 0));

        var alien = new byte[200 * 400 * 4];
        var rnd = new Random(17);
        for (var i = 0; i < alien.Length; i++) alien[i] = (byte)rnd.Next(256);
        for (var i = 3; i < alien.Length; i += 4) alien[i] = 255;

        var r = st.Append(alien);

        Assert.Equal(StitchStatus.NoOverlap, r.Status);
        Assert.Equal(400, st.ContentHeight);
    }

    [Fact]
    public void FallbackNeverShrinksContentOnRollback()
    {
        // 兜底走回滚方向时，也绝不能把已拼内容截短。
        // 主通道此时多半自己就能处理，这里钉住「两条通道都不能让图变短」这条总契约。
        var w = 1024;
        var h = 400;

        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        st.Append(Frame(w, h, 200));
        var tall = st.ContentHeight;
        Assert.Equal(h + 200, tall);

        // 回滚到 100：内容可能有伪影，两条通道都得给出「Ok 但不缩短」。
        var back = st.Append(WithArtifact(Frame(w, h, 100), w, h, 20));

        Assert.Equal(StitchStatus.Ok, back.Status);
        Assert.Equal(tall, st.ContentHeight);
        Assert.Equal(100, st.Offset);
    }

    [Fact]
    public void LastDyTracksAcceptedMotion()
    {
        // 惯性先验要有意义，LastDy 必须跟上最近一次成功拼接的位移。
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));
        Assert.Equal(0, st.LastDy);

        st.Append(Frame(w, 400, 60));
        Assert.Equal(60, st.LastDy);

        st.Append(Frame(w, 400, 120));
        Assert.Equal(60, st.LastDy);   // 本次位移又是 60

        // 回滚：LastDy 也要跟着变成负值，否则下一轮先验会指错方向。
        st.Append(Frame(w, 400, 60));
        Assert.Equal(-60, st.LastDy);
    }

    [Fact]
    public void InertialPriorSkipsLcsButKeepsExactOffset()
    {
        // 稳态自动滚动：每轮步长相同。第 N 轮的 LastDy 就是第 N+1 轮最好的先验，
        // 直接短路返回，不需要走 LCS。结果必须和主通道逐行一致。
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));

        // 前两轮建立先验。
        Assert.Equal(60, st.Append(Frame(w, 400, 60)).Dy);
        Assert.Equal(60, st.Append(Frame(w, 400, 120)).Dy);

        // 第三轮命中惯性先验（内部走 Refine 短路），位移必须仍然精确。
        var r = st.Append(Frame(w, 400, 180));
        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.Equal(60, r.Dy);
        Assert.Equal(400 + 180, st.ContentHeight);
    }

    [Fact]
    public void InertialPriorDoesNotAcceptRollbackAsAdvance()
    {
        // 先验是 +60，但用户突然往回滚。短路**必须**也被「不能让图变短」检查挡住，
        // 否则会把回滚当成前进、拼出重复内容。
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));
        st.Append(Frame(w, 400, 60));
        st.Append(Frame(w, 400, 120));
        var tall = st.ContentHeight;

        // 往回滚 60 行（相对上一帧是 -60）。
        var back = st.Append(Frame(w, 400, 60));

        Assert.Equal(StitchStatus.Ok, back.Status);
        Assert.Equal(-60, back.Dy);
        Assert.Equal(tall, st.ContentHeight);   // 一条行都没多出来
        Assert.Equal(60, st.Offset);
    }

    [Fact]
    public void InertialPriorDoesNotRegrowAfterRollback()
    {
        // 回滚之后先验已被更新为负值；再往前滚必须恢复正常，且不能凭空长高。
        var w = 200;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, 400, 0));
        st.Append(Frame(w, 400, 200));
        var tall = st.ContentHeight;

        st.Append(Frame(w, 400, 0));        // 回滚到底
        Assert.Equal(tall, st.ContentHeight);

        st.Append(Frame(w, 400, 200));      // 再前进
        Assert.Equal(tall, st.ContentHeight);
    }
}

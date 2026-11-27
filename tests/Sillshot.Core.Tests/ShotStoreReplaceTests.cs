using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sillshot.Core;
using Xunit;

/// <summary>
/// 「右键编辑标注」的结果原地替换（v0.3.5）。
///
/// 语义：编辑某张图后，用新位图替换它，但**保持 id / 创建时间 / 队龄 / 钉住状态**不变——
/// 用户看到的是"这张图变了"，而不是"多了一张新图"。
/// </summary>
public class ShotStoreReplaceTests
{
    private sealed class FakeClock : IClock
    {
        public DateTime Now { get; set; } = new(2026, 1, 1, 12, 0, 0);
    }

    private static BitmapSource Image(int w = 8, int h = 8)
    {
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, new byte[w * h * 4], w * 4);
        image.Freeze();
        return image;
    }

    [Fact]
    public void ReplaceSwapsImageButKeepsIdentity()
    {
        var store = new ShotStore(10, TimeSpan.Zero, long.MaxValue, new FakeClock());
        var shot = store.Add(Image(8, 8));

        var edited = Image(16, 16);
        var ok = store.ReplaceImage(shot.Id, edited);

        Assert.True(ok);
        var now = store.Shots.Single(s => s.Id == shot.Id);
        Assert.Equal(16, now.Image.PixelWidth);
        Assert.Equal(shot.CreatedAt, now.CreatedAt);
    }

    [Fact]
    public void ReplaceKeepsPinnedState()
    {
        var store = new ShotStore(10, TimeSpan.Zero, long.MaxValue, new FakeClock());
        var shot = store.Add(Image());
        store.SetPinned(shot.Id, true);

        store.ReplaceImage(shot.Id, Image(16, 16));

        Assert.True(store.Shots.Single(s => s.Id == shot.Id).Pinned);
    }

    [Fact]
    public void ReplaceKeepsQueueOrder()
    {
        var store = new ShotStore(10, TimeSpan.Zero, long.MaxValue, new FakeClock());
        var a = store.Add(Image());
        var b = store.Add(Image());
        var c = store.Add(Image());

        store.ReplaceImage(b.Id, Image(16, 16));

        // b 仍在中间原位，不该跑到队尾
        var order = store.Shots.Select(s => s.Id).ToList();
        Assert.Equal(new[] { a.Id, b.Id, c.Id }, order);
    }

    [Fact]
    public void ReplaceUnknownIdReturnsFalse()
    {
        var store = new ShotStore(10, TimeSpan.Zero, long.MaxValue, new FakeClock());
        Assert.False(store.ReplaceImage(Guid.NewGuid(), Image()));
    }

    [Fact]
    public void ReplaceRejectsTextShots()
    {
        var store = new ShotStore(10, TimeSpan.Zero, long.MaxValue, new FakeClock());
        var note = store.AddText("一段文字");

        // 便笺没有位图，替换在语义上无意义，应明确拒绝而不是悄悄改成图片。
        Assert.False(store.ReplaceImage(note.Id, Image()));
    }

    [Fact]
    public void ReplaceRaisesChanged()
    {
        var store = new ShotStore(10, TimeSpan.Zero, long.MaxValue, new FakeClock());
        var shot = store.Add(Image());

        var raised = 0;
        store.Changed += (_, _) => raised++;
        store.ReplaceImage(shot.Id, Image(16, 16));

        Assert.Equal(1, raised);
    }

    [Fact]
    public void ReplaceUpdatesByteAccounting()
    {
        // 预算 20000 字节：8x8 图占 256，100x100 占 40000。
        // 换成大图后记账必须按新尺寸更新，否则预算会一直按 256 算、内存悄悄超标。
        var store = new ShotStore(10, TimeSpan.Zero, 20000, new FakeClock());
        var small = store.Add(Image(8, 8));

        store.ReplaceImage(small.Id, Image(100, 100));

        // 大图已超预算：新加一张时应当把它淘汰掉，证明记账确实更新了。
        var extra = store.Add(Image(50, 50));
        Assert.Contains(store.Shots, s => s.Id == extra.Id);
        Assert.DoesNotContain(store.Shots, s => s.Id == small.Id);
    }
}

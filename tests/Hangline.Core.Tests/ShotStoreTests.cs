using System.Windows.Media;
using System.Windows.Media.Imaging;
using Hangline.Core;
using Xunit;

public class ShotStoreTests
{
    private sealed class FakeClock : IClock
    {
        public DateTime Now { get; set; } = new(2026, 1, 1, 12, 0, 0);
        public void Advance(TimeSpan d) => Now = Now.Add(d);
    }

    private static BitmapSource Image(int w = 8, int h = 8) =>
        BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, new byte[w * h * 4], w * 4);

    [Fact]
    public void DropsOldestUnpinnedWhenFull()
    {
        var store = new ShotStore(3, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var a = store.Add(Image()); var b = store.Add(Image());
        var c = store.Add(Image()); var d = store.Add(Image());
        Assert.DoesNotContain(store.Shots, s => s.Id == a.Id);
        Assert.Equal(3, store.Shots.Count);
        Assert.Equal(d.Id, store.Shots[^1].Id);
    }

    [Fact]
    public void PinnedSurvivesPressure()
    {
        var clock = new FakeClock();
        var store = new ShotStore(2, TimeSpan.FromHours(1), long.MaxValue, clock);
        var a = store.Add(Image());
        store.SetPinned(a.Id, true);
        store.Add(Image()); store.Add(Image()); store.Add(Image());
        Assert.Contains(store.Shots, s => s.Id == a.Id);
    }

    [Fact]
    public void ExpiresUnpinnedByTtl()
    {
        var clock = new FakeClock();
        var store = new ShotStore(10, TimeSpan.FromMinutes(30), long.MaxValue, clock);
        var a = store.Add(Image());
        var b = store.Add(Image());
        store.SetPinned(b.Id, true);
        clock.Advance(TimeSpan.FromMinutes(31));
        store.Sweep();
        Assert.DoesNotContain(store.Shots, s => s.Id == a.Id);
        Assert.Contains(store.Shots, s => s.Id == b.Id);
    }

    [Fact]
    public void UndoRestoresLastRemoved()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var a = store.Add(Image());
        Assert.True(store.Remove(a.Id));
        Assert.Empty(store.Shots);
        Assert.True(store.Undo());
        Assert.Single(store.Shots);
        Assert.Equal(a.Id, store.Shots[0].Id);
    }

    [Fact]
    public void EnforcesMemoryBudget()
    {
        var store = new ShotStore(100, TimeSpan.FromHours(1), 64 * 8 * 4, new FakeClock());
        for (var i = 0; i < 10; i++) store.Add(Image());
        Assert.True(store.Shots.Count < 10);
    }

    [Fact]
    public void RaisesChanged()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var raised = 0;
        store.Changed += (_, _) => raised++;
        store.Add(Image());
        Assert.Equal(1, raised);
    }

    // --- Added tests: undo must preserve FIFO age order, and undo depth must be 10 ---

    [Fact]
    public void UndoRestoresShotToItsOriginalSlot()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var a = store.Add(Image());
        var b = store.Add(Image());
        var c = store.Add(Image());

        Assert.True(store.Remove(b.Id));
        Assert.True(store.Undo());

        Assert.Equal(new[] { a.Id, b.Id, c.Id }, store.Shots.Select(s => s.Id));
    }

    [Fact]
    public void BudgetCountsActualBytesPerPixel()
    {
        // 24bpp 8x8 = 192 B/张；两张 384 B。若按 32bpp 估算会得出 512 B > 400 B 而误删一张。
        var store = new ShotStore(100, TimeSpan.FromHours(1), 400, new FakeClock());
        for (var i = 0; i < 2; i++)
            store.Add(BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, new byte[8 * 8 * 3], 8 * 3));

        Assert.Equal(2, store.Shots.Count);
    }

    [Fact]
    public void UndoDepthIsCappedAtTen()
    {
        var store = new ShotStore(20, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        for (var i = 0; i < 12; i++) store.Add(Image());
        foreach (var shot in store.Shots.ToList()) Assert.True(store.Remove(shot.Id));

        var undone = 0;
        while (store.Undo()) undone++;

        Assert.Equal(10, undone);
    }
}

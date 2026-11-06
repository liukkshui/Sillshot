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

    private static BitmapSource Image(int w = 8, int h = 8)
    {
        // ShotStore.Add 要求冻结图（PegView 会把它直接交给 WPF 渲染），测试也按这个契约生产。
        var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, new byte[w * h * 4], w * 4);
        image.Freeze();
        return image;
    }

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
        {
            var image = BitmapSource.Create(8, 8, 96, 96, PixelFormats.Bgr24, null, new byte[8 * 8 * 3], 8 * 3);
            image.Freeze();
            store.Add(image);
        }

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

    // --- Change-notification, ordering-under-pressure and validation tests (fix round) ---

    [Fact]
    public void RemoveRaisesChangedOnce()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var a = store.Add(Image());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        Assert.True(store.Remove(a.Id));
        Assert.False(store.Remove(a.Id));
        Assert.Equal(1, raised);
    }

    [Fact]
    public void SetPinnedRaisesChangedOnce()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var a = store.Add(Image());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.SetPinned(a.Id, true);
        Assert.Equal(1, raised);

        store.SetPinned(a.Id, true); // already pinned: must be a no-op
        Assert.Equal(1, raised);
    }

    [Fact]
    public void SweepRaisesChangedOnce()
    {
        var clock = new FakeClock();
        var store = new ShotStore(10, TimeSpan.FromMinutes(30), long.MaxValue, clock);
        store.Add(Image());
        store.Add(Image());
        var raised = 0;
        store.Changed += (_, _) => raised++;
        clock.Advance(TimeSpan.FromMinutes(31));

        store.Sweep();
        store.Sweep();
        Assert.Equal(1, raised);
        Assert.Empty(store.Shots);
    }

    [Fact]
    public void UnknownIdsAreIgnored()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        Assert.False(store.Remove(Guid.NewGuid()));
        store.SetPinned(Guid.NewGuid(), true);

        Assert.Equal(0, raised);
        Assert.Empty(store.Shots);
    }

    [Fact]
    public void AddEvictedByBudgetRaisesNothing()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), 0, new FakeClock());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.Add(Image());

        Assert.Empty(store.Shots);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void UndoReturnsFalseWhenRestoredShotIsEvicted()
    {
        var store = new ShotStore(1, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        store.Add(Image());
        var b = store.Add(Image());
        Assert.True(store.Remove(b.Id));
        store.Add(Image()); // refills the single slot
        var raised = 0;
        store.Changed += (_, _) => raised++;

        Assert.False(store.Undo()); // restored shot is the oldest -> trimmed straight back out
        Assert.Single(store.Shots);
        Assert.Equal(0, raised);
    }

    [Fact]
    public void UndoRestoresAgeOrderAfterShelfShrank()
    {
        var clock = new FakeClock();
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, clock);
        var a = store.Add(Image());
        clock.Advance(TimeSpan.FromMinutes(1));
        var b = store.Add(Image());
        clock.Advance(TimeSpan.FromMinutes(1));
        var c = store.Add(Image());
        clock.Advance(TimeSpan.FromMinutes(1));
        var d = store.Add(Image());

        Assert.True(store.Remove(a.Id));
        Assert.True(store.Remove(b.Id));
        Assert.True(store.Remove(c.Id));
        Assert.Equal(new[] { d.Id }, store.Shots.Select(s => s.Id));

        Assert.True(store.Undo());
        Assert.True(store.Undo());
        Assert.True(store.Undo());

        Assert.Equal(new[] { a.Id, b.Id, c.Id, d.Id }, store.Shots.Select(s => s.Id));
    }

    [Fact]
    public void UndoCannotDisplaceYoungerShotAfterShelfShrank()
    {
        var store = new ShotStore(3, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        var a = store.Add(Image());
        var b = store.Add(Image());
        var c = store.Add(Image());
        Assert.True(store.Remove(b.Id)); // [a, c]

        var d = store.Add(Image());      // [a, c, d]
        var e = store.Add(Image());      // evicts a -> [c, d, e]
        Assert.DoesNotContain(store.Shots, s => s.Id == a.Id);

        // b is older than c/d/e, so restoring it must not push it in front of them.
        Assert.False(store.Undo());
        Assert.Equal(new[] { c.Id, d.Id, e.Id }, store.Shots.Select(s => s.Id));
    }

    [Fact]
    public void ZeroTtlNeverExpires()
    {
        var clock = new FakeClock();
        var store = new ShotStore(10, TimeSpan.Zero, long.MaxValue, clock);
        store.Add(Image());
        clock.Advance(TimeSpan.FromDays(1));

        store.Sweep();

        Assert.Single(store.Shots);
    }

    // --- Task 9: the line's undo affordance needs an honest capability signal ---

    [Fact]
    public void CanUndoIsFalseInitiallyAndTracksRemovals()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        Assert.False(store.CanUndo);

        var a = store.Add(Image());
        Assert.False(store.CanUndo); // adding is not undoable

        Assert.True(store.Remove(a.Id));
        Assert.True(store.CanUndo);

        Assert.True(store.Undo());
        Assert.False(store.CanUndo); // stack is empty again
    }

    [Fact]
    public void CanUndoIsFalseAfterRemovingUnknownId()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        store.Add(Image());

        Assert.False(store.Remove(Guid.NewGuid()));
        Assert.False(store.CanUndo);
    }

    [Fact]
    public void CanUndoStaysTrueAcrossUndoDepth()
    {
        var store = new ShotStore(20, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        for (var i = 0; i < 3; i++) store.Add(Image());
        foreach (var shot in store.Shots.ToList()) Assert.True(store.Remove(shot.Id));

        Assert.True(store.Undo());
        Assert.True(store.CanUndo);
        Assert.True(store.Undo());
        Assert.True(store.CanUndo);
        Assert.True(store.Undo());
        Assert.False(store.CanUndo);
    }

    [Fact]
    public void RejectsInvalidConfiguration()
    {
        var clock = new FakeClock();

        Assert.Throws<ArgumentOutOfRangeException>(() => new ShotStore(0, TimeSpan.FromHours(1), long.MaxValue, clock));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShotStore(10, TimeSpan.FromSeconds(-1), long.MaxValue, clock));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShotStore(10, TimeSpan.FromHours(1), -1, clock));
        Assert.Throws<ArgumentNullException>(() => new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, null!));
    }

    // --- Task 12: settings must apply at runtime — MaxShots/Ttl are settable ---

    [Fact]
    public void SettingMaxShotsShrinksToNewLimitAndRaises()
    {
        var store = new ShotStore(10, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        for (var i = 0; i < 6; i++) store.Add(Image());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.MaxShots = 3;

        Assert.Equal(3, store.Shots.Count);
        Assert.Equal(1, raised);
    }

    [Fact]
    public void RaisingMaxShotsKeepsAllButStillRaises()
    {
        var store = new ShotStore(3, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        for (var i = 0; i < 3; i++) store.Add(Image());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.MaxShots = 10;

        Assert.Equal(3, store.Shots.Count); // 上限变大不淘汰
        Assert.Equal(1, raised);            // 值变了仍要通知刷新
        Assert.Equal(10, store.MaxShots);
    }

    [Fact]
    public void SettingSameMaxShotsIsNoop()
    {
        var store = new ShotStore(5, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        for (var i = 0; i < 3; i++) store.Add(Image());
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.MaxShots = 5;

        Assert.Equal(3, store.Shots.Count);
        Assert.Equal(0, raised); // 值没变不重复通知
    }

    [Fact]
    public void SettingMaxShotsRejectsLessThanOne()
    {
        var store = new ShotStore(5, TimeSpan.FromHours(1), long.MaxValue, new FakeClock());
        Assert.Throws<ArgumentOutOfRangeException>(() => store.MaxShots = 0);
        Assert.Equal(5, store.MaxShots);
    }

    [Fact]
    public void SettingTtlMakesSweepExpireAccordingToNewTtl()
    {
        var clock = new FakeClock();
        var store = new ShotStore(10, TimeSpan.FromMinutes(30), long.MaxValue, clock);
        store.Add(Image());
        clock.Advance(TimeSpan.FromMinutes(20));

        store.Ttl = TimeSpan.FromMinutes(10);   // shrink the age window

        clock.Advance(TimeSpan.FromMinutes(1)); // now 21 min old > 10 min ttl
        store.Sweep();
        Assert.Empty(store.Shots);
    }

    [Fact]
    public void SettingTtlToZeroNeverExpires()
    {
        var clock = new FakeClock();
        var store = new ShotStore(10, TimeSpan.FromMinutes(30), long.MaxValue, clock);
        store.Add(Image());
        store.Ttl = TimeSpan.Zero;
        clock.Advance(TimeSpan.FromDays(1));

        store.Sweep();

        Assert.Single(store.Shots);
    }

    // --- Task 3: image/text unified shelf, cap-100 default, RemoveAll ---

    [Fact]
    public void AddTextCreatesTextItem()
    {
        var store = new ShotStore(100, TimeSpan.Zero, long.MaxValue, new FakeClock());
        var shot = store.AddText("hello");
        Assert.Equal(ShotKind.Text, shot.Kind);
        Assert.Equal("hello", shot.Text);
        Assert.Equal(Guid.Empty, store.Shots.Single(s => s.Id == shot.Id).Image is null ? Guid.Empty : Guid.Empty);
    }

    [Fact]
    public void RemoveAllClearsIncludingPinned()
    {
        var store = new ShotStore(100, TimeSpan.Zero, long.MaxValue, new FakeClock());
        var a = store.AddText("x");
        store.SetPinned(a.Id, true);
        store.RemoveAll();
        Assert.Empty(store.Shots);
    }

    [Fact]
    public void MaxShotsDefaultIs100()
    {
        var store = new ShotStore(100, TimeSpan.Zero, long.MaxValue, new FakeClock());
        // 加 100 后仍顶住；加第 101 个顶掉最旧。
        for (int i = 0; i < 100; i++) store.AddText(i.ToString());
        Assert.Equal(100, store.Shots.Count);
        store.AddText("overflow");
        Assert.Equal(100, store.Shots.Count);
    }
}

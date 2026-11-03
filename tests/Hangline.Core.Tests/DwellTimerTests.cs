using Hangline.Core;
using Xunit;

public class DwellTimerTests
{
    private sealed class FakeClock : IClock
    {
        public DateTime Now { get; set; } = new(2026, 1, 1, 12, 0, 0);
        public void Advance(int ms) => Now = Now.AddMilliseconds(ms);
    }

    [Fact]
    public void TriggersAfterThreshold()
    {
        var clock = new FakeClock();
        var dwell = new DwellTimer(clock, TimeSpan.FromMilliseconds(150));
        dwell.Enter();
        clock.Advance(149);
        Assert.False(dwell.Tick());
        clock.Advance(2);
        Assert.True(dwell.Tick());
        Assert.False(dwell.Tick()); // 触发后复位
    }

    [Fact]
    public void LeaveCancels()
    {
        var clock = new FakeClock();
        var dwell = new DwellTimer(clock, TimeSpan.FromMilliseconds(150));
        dwell.Enter();
        clock.Advance(100);
        dwell.Leave();
        clock.Advance(500);
        Assert.False(dwell.Tick());
    }
}

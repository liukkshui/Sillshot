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

    [Fact]
    public void RearmsAfterFire()
    {
        var clock = new FakeClock();
        var dwell = new DwellTimer(clock, TimeSpan.FromMilliseconds(150));

        dwell.Enter();
        clock.Advance(200);
        Assert.True(dwell.Tick()); // 第一次进入触发

        // 未 Leave 再次 Enter（例如窗口 Hide/Show 后再次 MouseEnter）：必须重新计时
        dwell.Enter();
        clock.Advance(200);
        Assert.True(dwell.Tick());

        // Leave 取消后再次进入：重新计时并再次触发
        dwell.Leave();
        clock.Advance(500);
        Assert.False(dwell.Tick());
        dwell.Enter();
        clock.Advance(200);
        Assert.True(dwell.Tick());
    }
}

using Sillshot.Core;
using Xunit;

public class SpringTests
{
    [Fact]
    public void SettlesAtTarget()
    {
        var s = new Spring(0) { Target = 300 };
        var t = 0.0;
        while (!s.Step(1.0 / 120.0) && t < 3.0) t += 1.0 / 120.0;
        Assert.True(t < 1.5, $"settled too late: {t:F2}s");
        Assert.Equal(300, s.Value, 1);
    }

    [Fact]
    public void OvershootIsBounded()
    {
        var s = new Spring(0) { Target = 300 };
        var max = 0.0;
        for (var i = 0; i < 400; i++)
        {
            s.Step(1.0 / 120.0);
            max = Math.Max(max, s.Value);
        }
        Assert.InRange(max, 300, 345); // 允许 15% 过冲，不能颠出屏幕
    }

    [Fact]
    public void ClampsLargeDt()
    {
        var s = new Spring(0) { Target = 300 };
        s.Step(5.0); // 断点后的大 dt 不能让位置瞬移
        Assert.True(s.Value <= 300);
    }

    [Fact]
    public void IgnoresNegativeDt()
    {
        var s = new Spring(0) { Target = 300 };
        s.Step(-0.05); // 时钟回拨：负 dt 不能挪动位置
        Assert.Equal(0, s.Value);
        Assert.Equal(0, s.Velocity);
    }

    [Fact]
    public void JumpToSetsValueAndTargetAndStopsMotion()
    {
        var s = new Spring(0) { Target = 300 };
        for (var i = 0; i < 5; i++) s.Step(1.0 / 120.0);
        Assert.NotEqual(0, s.Velocity);

        s.JumpTo(-220);

        Assert.Equal(-220, s.Value);
        Assert.Equal(-220, s.Target);
        Assert.Equal(0, s.Velocity);
        Assert.True(s.Step(1.0 / 120.0)); // 已经在目标上：下一步立刻判定稳定
        Assert.Equal(-220, s.Value);
    }

    [Fact]
    public void KickAddsVelocityWithoutMovingPosition()
    {
        var s = new Spring(10);
        s.Kick(-40);

        Assert.Equal(10, s.Value);
        Assert.Equal(10, s.Target);
        Assert.Equal(-40, s.Velocity);

        s.Kick(15); // 叠加，而不是覆盖
        Assert.Equal(-25, s.Velocity);
        Assert.Equal(10, s.Value);
    }

    [Fact]
    public void JumpToLeavesNoResidualKick()
    {
        var s = new Spring(0) { Target = 100 };
        s.Kick(500);

        s.JumpTo(100);

        Assert.Equal(0, s.Velocity);
        Assert.True(s.Step(1.0 / 120.0));
        Assert.Equal(100, s.Value);
    }
}

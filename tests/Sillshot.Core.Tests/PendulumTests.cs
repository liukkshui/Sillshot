using Sillshot.Core.Physics;
using Xunit;

public class PendulumTests
{
    private static Pendulum Make(double theta0 = 0.4, double damp = 0.15) =>
        new(theta0, 0, 1.0, damp) { Gravity = 9.81 };

    [Fact]
    public void PendulumSwingAndDecay()
    {
        var p = Make(theta0: 0.4, damp: 0.15);
        var maxAmp = 0.0;
        var sawBothSides = false;
        var overshotPastStart = false;
        for (var i = 0; i < 2000; i++)   // ~66s @ dt=1/30，足够欠阻尼静止
        {
            if (p.Step(1.0 / 30.0)) break;
            maxAmp = Math.Max(maxAmp, Math.Abs(p.Theta));
            if (p.Theta < -0.1) sawBothSides = true;   // 摆过了平衡点另一侧
            if (Math.Abs(p.Theta) > 0.4 + 1e-9) overshotPastStart = true;
        }
        // 真实单摆（能量守恒）从初始角释放，振幅不会超过初始角（无过冲超出发射角）。
        // 断言：摆确实双向摆动、振幅物理有界、始终未超过初始角，并最终静止到平衡附近。
        Assert.True(sawBothSides, "摆应越过平衡点摆到另一侧");
        Assert.False(overshotPastStart, "真实单摆振幅不应超过初始发射角");
        Assert.InRange(maxAmp, 0.3, 0.401);
        Assert.InRange(p.Theta, -0.05, 0.05); // 最终静止在平衡点附近
        Assert.InRange(p.Omega, -0.1, 0.1);
    }

    [Fact]
    public void HigherDampingSettlesFaster()
    {
        var p = Make(theta0: 0.4, damp: 0.9);
        var steps = 0;
        while (!p.Step(1.0 / 30.0) && steps < 2000) steps++;
        Assert.True(steps < 400, $"too slow: {steps}");
    }

    [Fact]
    public void StepClampsLargeDt()
    {
        var p = Make(0.3, 0.1);
        var prevTheta = p.Theta;
        p.Step(5.0);   // 大 dt 必须被夹住
        Assert.True(Math.Abs(p.Theta - prevTheta) < 0.5, "大 dt 不应导致瞬间大位移");
    }

    [Fact]
    public void KickAddsVelocity()
    {
        var p = Make(0, 0.1);
        p.Kick(2.0);
        Assert.True(p.Omega > 1.9, "kick 应增加角速度");
    }

    [Fact]
    public void SetThetaReplacesAngle()
    {
        var p = Make(0.1, 0.2);
        p.SetTheta(-0.42);
        Assert.Equal(-0.42, p.Theta);
    }

    [Fact]
    public void SetStateSetsBoth()
    {
        var p = Make(0.1, 0.2);
        p.SetState(0.5, 0.9);
        Assert.Equal(0.5, p.Theta);
        Assert.Equal(0.9, p.Omega);
    }
}
namespace Hangline.Core;

/// <summary>
/// 阻尼弹簧积分器。k=180、c=22：ζ = 22/(2√180) ≈ 0.82，本身是欠阻尼；
/// 但显式欧拉在真实 ~15.6ms 的 tick 下会带来额外数值阻尼，实测回弹仅约 0.2px。
/// 两个常数由计划固定，这里只记录真实手感。
/// </summary>
public sealed class Spring
{
    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; set; }
    public double Stiffness { get; init; } = 180;
    public double Damping { get; init; } = 22;

    public Spring(double initial)
    {
        Value = initial;
        Target = initial;
    }

    /// <summary>瞬移到某个位置（Value 与 Target 一起改），并清掉残余速度。</summary>
    public void JumpTo(double value)
    {
        Value = value;
        Target = value;
        Velocity = 0;
    }

    /// <summary>给弹簧一个外部冲量，位置和 Target 保持不变。</summary>
    public void Kick(double velocity)
    {
        Velocity += velocity;
    }

    public bool Step(double dt)
    {
        dt = Math.Clamp(dt, 0.0, 1.0 / 30.0);
        var accel = -Stiffness * (Value - Target) - Damping * Velocity;
        Velocity += accel * dt;
        Value += Velocity * dt;

        if (Math.Abs(Value - Target) < 0.5 && Math.Abs(Velocity) < 5)
        {
            Value = Target;
            Velocity = 0;
            return true;
        }
        return false;
    }
}

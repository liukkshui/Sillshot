namespace Sillshot.Core;

/// <summary>阻尼弹簧积分器。k=180, c=22 对应约 0.35s 的临界阻尼手感。</summary>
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

    public bool Step(double dt)
    {
        dt = Math.Min(dt, 1.0 / 30.0);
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

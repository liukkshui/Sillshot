namespace Sillshot.Core.Physics;

/// <summary>
/// 绕固定支点旋转的单摆。运动方程（真实单摆，非线性）：
///   α = -(Gravity / Length) * sin(θ) - Damping * ω
/// 半隐式欧拉积分，dt 夹到 [0, 1/30]（半隐式对这种欠阻尼摆动足够稳定）。
/// </summary>
public sealed class Pendulum
{
    private const double MaxDt = 1.0 / 30.0;
    private const double ThetaSettle = 0.03;
    private const double OmegaSettle = 0.05;

    public double Theta { get; private set; }
    public double Omega { get; private set; }
    public double Length { get; init; } = 1.0;
    public double Gravity { get; init; } = 9.81;
    public double Damping { get; }

    public Pendulum(double theta0, double omega0, double length, double damping)
    {
        Theta = theta0;
        Omega = omega0;
        Length = length;
        Damping = damping;
    }

    public bool Step(double dt)
    {
        dt = Math.Clamp(dt, 0.0, MaxDt);
        var alpha = -(Gravity / Length) * Math.Sin(Theta) - Damping * Omega;
        Omega += alpha * dt;
        Theta += Omega * dt;

        if (Math.Abs(Theta) < ThetaSettle && Math.Abs(Omega) < OmegaSettle)
        {
            Theta = 0;
            Omega = 0;
            return true;
        }
        return false;
    }

    public void Kick(double v) => Omega += v;
}
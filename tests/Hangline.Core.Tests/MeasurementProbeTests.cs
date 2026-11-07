using Hangline.Core;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// Task 9 探针（不是产品测试，是给报告的"真实输出"证据）。
///
/// 覆盖两件事：
/// 1. 8 个测距单位各换算一次 96 px，把真实数值打进日志；
/// 2. 三种典型角（直角 / 钝角 / 零臂）各算一次，把真实度数打进日志。
///
/// 断言都很宽容（只校验量级/符号），精确值由 <see cref="MeasurementTests"/> 钉死；
/// 这里是给人看的证据，不是守卫。
/// </summary>
public class MeasurementProbeTests
{
    private readonly ITestOutputHelper _out;

    public MeasurementProbeTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void ProbeAllEightDistanceUnits()
    {
        // 输入统一用 96 px（= 1 英寸），这样每个单位的真实值都能一眼核对。
        _out.WriteLine($"输入：96 px（按 {Measurement.Dpi} DPI）");
        _out.WriteLine("单位 | Convert(96, unit) | PixelsPerUnit(unit) | 标签");
        foreach (var u in Enum.GetValues<DistanceUnit>())
        {
            var converted = Measurement.Convert(96, u);
            var perUnit = Measurement.PixelsPerUnit(u);
            _out.WriteLine(
                $"{Measurement.UnitLabel(u),-3} | {converted.ToString("F10"),-14} | " +
                $"{perUnit.ToString("F10"),-18} | {Measurement.DistanceLabel(96, u)}");
        }

        // 顺带把「1 个单位 = 多少像素」的完整口径也打出来（报告里引用）。
        _out.WriteLine("--- 反向口径：1 个单位 = 多少像素 ---");
        _out.WriteLine("1 px  = " + Measurement.PixelsPerUnit(DistanceUnit.Px) + " px");
        _out.WriteLine("1 in  = " + Measurement.PixelsPerUnit(DistanceUnit.In) + " px");
        _out.WriteLine("1 cm  = " + Measurement.PixelsPerUnit(DistanceUnit.Cm).ToString("F6") + " px");
        _out.WriteLine("1 mm  = " + Measurement.PixelsPerUnit(DistanceUnit.Mm).ToString("F6") + " px");
        _out.WriteLine("1 pt  = " + Measurement.PixelsPerUnit(DistanceUnit.Pt).ToString("F6") + " px");
        _out.WriteLine("1 ft  = " + Measurement.PixelsPerUnit(DistanceUnit.Ft).ToString("F6") + " px");
        _out.WriteLine("1 m   = " + Measurement.PixelsPerUnit(DistanceUnit.M).ToString("F6") + " px");
        _out.WriteLine("1 km  = " + Measurement.PixelsPerUnit(DistanceUnit.Km).ToString("F6") + " px");

        Assert.Equal(1.0, Measurement.Convert(96, DistanceUnit.In));
    }

    [Fact]
    public void ProbeThreeTypicalAngles()
    {
        // 直角：两臂正交于原点。
        var right = Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(100, 0), new Vec2(0, 100));
        _out.WriteLine($"直角（顶点(0,0)、臂(100,0)/(0,100)）   = {right:F10}° → {Measurement.AngleLabel(right, AngleUnit.Degrees)}");

        // 钝角：(1,0) 与 (-1,1) → 135°。
        var obtuse = Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(100, 0), new Vec2(-100, 100));
        _out.WriteLine($"钝角（顶点(0,0)、臂(100,0)/(-100,100)）= {obtuse:F10}° → {Measurement.AngleLabel(obtuse, AngleUnit.Degrees)}");

        // 零臂：顶点与第一条臂重合。
        var zeroArm = Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(0, 0), new Vec2(100, 0));
        _out.WriteLine($"零臂（顶点与第一条臂重合）          = {zeroArm:F10}°（NaN? {double.IsNaN(zeroArm)}）");

        // 180° 边界（浮点误差会算出 180.0000001，Core 里已夹到 [0,180]）。
        var flat = Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(1, 0), new Vec2(-1, -1e-16));
        _out.WriteLine($"近 180°（臂(1,0)/(-1,-1e-16)）      = {flat:F10}°（夹后仍在 [0,180]）");

        // 三种角对应的标签锚点（报告里说明"标签不挡线"用）。
        _out.WriteLine("--- 标签锚点（原图像素） ---");
        var rightAnchor = Measurement.AngleLabelAnchor(
            new Vec2(0, 0), new Vec2(100, 0), new Vec2(0, 100));
        _out.WriteLine($"直角锚点 = ({rightAnchor.Position.X:F6}, {rightAnchor.Position.Y:F6}) " +
                       $"align={rightAnchor.Align}");
        var flatAnchor = Measurement.AngleLabelAnchor(
            new Vec2(0, 0), new Vec2(100, 0), new Vec2(-100, 0));
        _out.WriteLine($"平角锚点 = ({flatAnchor.Position.X:F6}, {flatAnchor.Position.Y:F6}) " +
                       $"align={flatAnchor.Align}");
        var distAnchor = Measurement.DistanceLabelAnchor(
            new Vec2(0, 0), new Vec2(100, 0));
        _out.WriteLine($"水平测距锚点 = ({distAnchor.Position.X:F6}, {distAnchor.Position.Y:F6}) " +
                       $"align={distAnchor.Align}");
        var vertAnchor = Measurement.DistanceLabelAnchor(
            new Vec2(50, 0), new Vec2(50, 100));
        _out.WriteLine($"竖直测距锚点 = ({vertAnchor.Position.X:F6}, {vertAnchor.Position.Y:F6}) " +
                       $"align={vertAnchor.Align}");

        Assert.Equal(90.0, right, 1e-9);
        Assert.Equal(135.0, obtuse, 1e-9);
        Assert.Equal(0.0, zeroArm);
    }
}

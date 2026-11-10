using Hangline.Core;
using Xunit;

/// <summary>
/// 测距 / 测角纯逻辑（v0.4.1 Task 9）。
///
/// 换算基准固定 **96 DPI**（1 in = 96 px）。
/// <see cref="Measurement.Convert"/> 的语义是「像素 → 目标单位」（Convert(96, In) == 1），
/// 反过来问「1 个单位等于多少像素」用 <see cref="Measurement.PixelsPerUnit"/>（1 cm ≈ 37.795 px）。
/// 两个方向分开，才不会把 2.54 和 37.795 这两个数搞混。
/// </summary>
public class MeasurementTests
{
    // ---------------- 单位换算（96 DPI） --------------

    [Fact]
    public void OneInchIsNinetySixPixels()
    {
        // 基准定义：96 px = 1 in。
        Assert.Equal(1.0, Measurement.Convert(96, DistanceUnit.In));
        Assert.Equal(96.0, Measurement.PixelsPerUnit(DistanceUnit.In));
    }

    [Fact]
    public void OneCmIsAboutThirtySevenPointSevenNinePixels()
    {
        // 两个口径都要钉死，否则很容易把「96 px = 2.54 cm」写反成「96 px = 37.795 cm」。
        Assert.Equal(96 / 2.54, Measurement.PixelsPerUnit(DistanceUnit.Cm), 1e-6);
        // 1 cm ≈ 37.795275590551178 px（容差 1e-6）
        Assert.Equal(37.795275590551178, Measurement.PixelsPerUnit(DistanceUnit.Cm), 1e-6);
        // 96 px 恰好是 2.54 cm（容差远小于 1e-6，只为容浮点舍入）
        Assert.Equal(2.54, Measurement.Convert(96, DistanceUnit.Cm), 1e-9);
    }

    [Fact]
    public void PtIsThreeQuartersOfAPixel()
    {
        // 1 pt = 72/96 px = 0.75 px
        Assert.Equal(0.75, Measurement.Convert(1, DistanceUnit.Pt), 1e-12);
    }

    [Fact]
    public void FtIsTwelveInches()
    {
        // 1 ft = 12 in = 1152 px
        Assert.Equal(1.0, Measurement.Convert(12 * 96, DistanceUnit.Ft));
        Assert.Equal(1.0 / 12.0, Measurement.Convert(96, DistanceUnit.Ft), 1e-12);
        Assert.Equal(1152.0, Measurement.PixelsPerUnit(DistanceUnit.Ft));
    }

    [Fact]
    public void AllEightUnitsConvertNinetySixPixels()
    {
        // 报告里贴的 8 个真实数值就是这一条：96 px 换算到每一种单位。
        Assert.Equal(96.0, Measurement.Convert(96, DistanceUnit.Px), 1e-12);        //  96 px
        Assert.Equal(2.54, Measurement.Convert(96, DistanceUnit.Cm), 1e-9);         //   2.54 cm
        Assert.Equal(0.0254, Measurement.Convert(96, DistanceUnit.M), 1e-9);       //   0.0254 m
        Assert.Equal(0.0000254, Measurement.Convert(96, DistanceUnit.Km), 1e-12);  //  25.4 µm... 见下
        Assert.Equal(25.4, Measurement.Convert(96, DistanceUnit.Mm), 1e-9);        //  25.4 mm
        Assert.Equal(72.0, Measurement.Convert(96, DistanceUnit.Pt), 1e-12);       //  72 pt
        Assert.Equal(1.0, Measurement.Convert(96, DistanceUnit.In), 1e-12);        //   1 in
        Assert.Equal(1.0 / 12.0, Measurement.Convert(96, DistanceUnit.Ft), 1e-12); // 0.0833 ft
    }

    [Fact]
    public void UnitLabelForAllEightUnits()
    {
        // 中文 UI 里单位短名一律用国际上通用的符号，不翻译成「英寸」「厘米」。
        Assert.Equal("px", Measurement.UnitLabel(DistanceUnit.Px));
        Assert.Equal("cm", Measurement.UnitLabel(DistanceUnit.Cm));
        Assert.Equal("m", Measurement.UnitLabel(DistanceUnit.M));
        Assert.Equal("km", Measurement.UnitLabel(DistanceUnit.Km));
        Assert.Equal("mm", Measurement.UnitLabel(DistanceUnit.Mm));
        Assert.Equal("pt", Measurement.UnitLabel(DistanceUnit.Pt));
        Assert.Equal("in", Measurement.UnitLabel(DistanceUnit.In));
        Assert.Equal("ft", Measurement.UnitLabel(DistanceUnit.Ft));
    }

    // ---------------- 测距标签 --------------

    [Fact]
    public void DistanceLabelPxHasNoDecimals()
    {
        // 像素当单位时小数没有意义（152.37 px 读起来像伪精度），默认取 0 位。
        Assert.Equal("152 px", Measurement.DistanceLabel(152, DistanceUnit.Px));
        // 四舍五入（不是截断）：152.6 → 153
        Assert.Equal("153 px", Measurement.DistanceLabel(152.6, DistanceUnit.Px));
    }

    [Fact]
    public void DistanceLabelCmHasTwoDecimals()
    {
        // 物理单位默认 2 位小数：96 px = 2.54 cm。
        Assert.Equal("2.54 cm", Measurement.DistanceLabel(96, DistanceUnit.Cm));
        // 25.4 mm 这类整数也要补成两位，保证同列标签视觉对齐。
        Assert.Equal("25.40 mm", Measurement.DistanceLabel(96, DistanceUnit.Mm));
    }

    [Fact]
    public void DistanceLabelHonoursExplicitDecimals()
    {
        // 显式 decimals 覆盖默认策略（-1 才走默认）。
        Assert.Equal("300.00 px", Measurement.DistanceLabel(300, DistanceUnit.Px, 2));
        Assert.Equal("3 in", Measurement.DistanceLabel(288, DistanceUnit.In, 0));
    }

    // ---------------- 夹角 --------------

    [Fact]
    public void RightAngleIsNinetyDegrees()
    {
        // 顶点在原点：(1,0) 与 (0,1) 垂直。屏幕坐标 y 向下不影响夹角。
        Assert.Equal(90.0, Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 10)), 1e-9);
        // 平移顶点不影响结果。
        Assert.Equal(90.0, Measurement.AngleDegrees(
            new Vec2(50, 50), new Vec2(60, 50), new Vec2(50, 60)), 1e-9);
    }

    [Fact]
    public void ObtuseAngleExceedsNinety()
    {
        // (1,0) 与 (-1,1)：cos = -1/√2 → 135°。
        var deg = Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(-10, 10));
        Assert.Equal(135.0, deg, 1e-9);
        Assert.True(deg > 90, $"钝角 {deg} 应大于 90");
    }

    [Fact]
    public void ZeroLengthArmReturnsZero()
    {
        // 任一臂长度为 0 → 0，且**不能**是 NaN（NaN 会让标签显示成 "NaN°"）。
        var aZero = Measurement.AngleDegrees(new Vec2(0, 0), new Vec2(0, 0), new Vec2(10, 0));
        var bZero = Measurement.AngleDegrees(new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 0));
        var bothZero = Measurement.AngleDegrees(new Vec2(3, 4), new Vec2(3, 4), new Vec2(3, 4));

        Assert.Equal(0.0, aZero);
        Assert.Equal(0.0, bZero);
        Assert.Equal(0.0, bothZero);
        Assert.False(double.IsNaN(aZero) || double.IsNaN(bZero) || double.IsNaN(bothZero));

        // 臂端点含 NaN 时同样返回 0，不许把 NaN 传染给标签。
        Assert.Equal(0.0, Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(double.NaN, 0), new Vec2(10, 0)));
    }

    [Fact]
    public void AngleIsAlwaysWithinZeroToHundredEighty()
    {
        // 简报的硬性要求：浮点误差可能算出 180.0000001，必须夹到 [0,180]。
        // (1,0) 与 (-1,-1e-16) 在数学上是 180°，用浮点算出来会略大于 180。
        var almostStraight = Measurement.AngleDegrees(
            new Vec2(0, 0), new Vec2(1, 0), new Vec2(-1, -1e-16));
        Assert.InRange(almostStraight, 0.0, 180.0);

        // 扫一圈方向，逐个检查范围（任何象限都不许越界）。
        for (var i = 0; i <= 360; i++)
        {
            var rad = i * Math.PI / 180.0;
            var deg = Measurement.AngleDegrees(
                new Vec2(7, 7),
                new Vec2(7 + Math.Cos(0), 7 + Math.Sin(0)),
                new Vec2(7 + Math.Cos(rad), 7 + Math.Sin(rad)));
            Assert.InRange(deg, 0.0, 180.0);
        }

        // 反方向也一致（夹角无方向）。
        Assert.Equal(
            Measurement.AngleDegrees(new Vec2(0, 0), new Vec2(1, 0), new Vec2(0, 1)),
            Measurement.AngleDegrees(new Vec2(0, 0), new Vec2(0, 1), new Vec2(1, 0)));
    }

    [Fact]
    public void AngleLabelDegreesAndRadians()
    {
        // 测角默认「度 + 1 位小数」。
        Assert.Equal("90.0°", Measurement.AngleLabel(90, AngleUnit.Degrees));
        Assert.Equal("135.0°", Measurement.AngleLabel(135, AngleUnit.Degrees));
        // 弧度：90° = π/2 ≈ 1.5708 → 1 位小数 "1.6 rad"。
        Assert.Equal("1.6 rad", Measurement.AngleLabel(90, AngleUnit.Radians));
    }

    [Fact]
    public void AngleLabelUsesRequestedDecimals()
    {
        Assert.Equal("1.571 rad", Measurement.AngleLabel(90, AngleUnit.Radians, 3));
        Assert.Equal("45°", Measurement.AngleLabel(45, AngleUnit.Degrees, 0));
    }

    // ---------------- 标签锚点（"不挡线"） --------------

    [Fact]
    public void DistanceLabelAnchorIsAboveTheMidpoint()
    {
        // 横向线段：标签**底边中点**落在中点正上方 14 DIP —— 这样文字整体在线以上，不挡线。
        var anchor = Measurement.DistanceLabelAnchor(new Vec2(0, 0), new Vec2(100, 0));
        Assert.Equal(LabelAnchorAlign.BottomCenter, anchor.Align);
        Assert.Equal(50.0, anchor.Position.X, 1e-9);
        Assert.Equal(-14.0, anchor.Position.Y, 1e-9);
    }

    [Fact]
    public void DistanceLabelAnchorForVerticalSegmentGoesRight()
    {
        // 垂直线段：正上方放不下（标签会压着线），改放右侧 14 DIP，对齐方式是左边中点。
        var anchor = Measurement.DistanceLabelAnchor(new Vec2(50, 0), new Vec2(50, 100));
        Assert.Equal(LabelAnchorAlign.LeftCenter, anchor.Align);
        Assert.Equal(64.0, anchor.Position.X, 1e-9);
        Assert.Equal(50.0, anchor.Position.Y, 1e-9);
    }

    [Fact]
    public void AngleLabelAnchorSitsOnTheBisectorFortyPixelsOut()
    {
        // 顶点 (0,0)，两臂 (1,0) 与 (0,1)：角平分线方向是 (√2/2, √2/2)，距顶点 40。
        var anchor = Measurement.AngleLabelAnchor(
            new Vec2(0, 0), new Vec2(100, 0), new Vec2(0, 100));
        Assert.Equal(LabelAnchorAlign.Center, anchor.Align);
        Assert.Equal(40 * Math.Sqrt(0.5), anchor.Position.X, 1e-9);
        Assert.Equal(40 * Math.Sqrt(0.5), anchor.Position.Y, 1e-9);
        // 到顶点的距离必须正好是 40（这是简报指定的 40 DIP）。
        var dist = Math.Sqrt(anchor.Position.X * anchor.Position.X
                             + anchor.Position.Y * anchor.Position.Y);
        Assert.Equal(40.0, dist, 1e-9);
    }

    [Fact]
    public void AngleLabelAnchorForStraightAngleStaysFinite()
    {
        // 180° 时两臂单位向量相加为 0，角平分线未定义——必须给一个有限的替代方向，
        // 否则会算出 (NaN, NaN)，标签直接画到画布外面。
        var anchor = Measurement.AngleLabelAnchor(
            new Vec2(0, 0), new Vec2(100, 0), new Vec2(-100, 0));
        Assert.False(double.IsNaN(anchor.Position.X) || double.IsNaN(anchor.Position.Y));
        var dist = Math.Sqrt(anchor.Position.X * anchor.Position.X
                             + anchor.Position.Y * anchor.Position.Y);
        Assert.Equal(40.0, dist, 1e-9);

        // 零臂时退回顶点本身（不产生 NaN，也不至于把标签甩到别处）。
        var degenerate = Measurement.AngleLabelAnchor(
            new Vec2(0, 0), new Vec2(0, 0), new Vec2(100, 0));
        Assert.False(double.IsNaN(degenerate.Position.X) || double.IsNaN(degenerate.Position.Y));
        Assert.Equal(0.0, degenerate.Position.X);
        Assert.Equal(0.0, degenerate.Position.Y);
    }

    // ---------------- 锚点 → 落笔左上角 ----------------

    [Fact]
    public void LabelTopLeftHonoursTheThreeAlignments()
    {
        // 文字 60×18：三种对齐各算一次落笔点，UI 层直接用，不必各自猜偏移。
        var pos = new Vec2(100, 50);
        var anchor = new LabelAnchor(pos, LabelAnchorAlign.BottomCenter);
        AssertPointNear(new Vec2(70, 32), Measurement.LabelTopLeft(anchor, 60, 18));

        anchor = new LabelAnchor(pos, LabelAnchorAlign.LeftCenter);
        AssertPointNear(new Vec2(100, 41), Measurement.LabelTopLeft(anchor, 60, 18));

        anchor = new LabelAnchor(pos, LabelAnchorAlign.Center);
        AssertPointNear(new Vec2(70, 41), Measurement.LabelTopLeft(anchor, 60, 18));

        // 宽度/高度非法（NaN / 负数）时按 0 处理，不许把落笔点算成 NaN。
        var nan = Measurement.LabelTopLeft(
            new LabelAnchor(pos, LabelAnchorAlign.BottomCenter), double.NaN, -5);
        Assert.False(double.IsNaN(nan.X) || double.IsNaN(nan.Y));
    }

    // ---------------- 第 9 种单位：微米（v0.5.0） ----------------

    [Fact]
    public void UmIsTheTwentyFiveThousandFourHundredthOfAPixelRatio()
    {
        // 1 in = 96 px = 2.54 cm = 25400 µm，所以 96 px = 25400 µm。
        Assert.Equal(25400.0, Measurement.Convert(96, DistanceUnit.Um), 1e-9);
        // 反方向：1 µm = 96/25400 px ≈ 0.0037795 px（比 1 px 小三个数量级，别写成 25400/96）。
        Assert.Equal(96.0 / 25400.0, Measurement.PixelsPerUnit(DistanceUnit.Um), 1e-15);
    }

    [Fact]
    public void UmStaysConsistentWithMillimetre()
    {
        // 1 mm = 1000 µm，两条换算路径必须互相印证（否则说明中间量写错了量级）。
        var viaUm = Measurement.Convert(96, DistanceUnit.Um);
        var viaMm = Measurement.Convert(96, DistanceUnit.Mm);
        Assert.Equal(viaMm * 1000.0, viaUm, 1e-9);
    }

    [Fact]
    public void UmHasItsOwnLabel()
    {
        // 微米的国际符号是 µm；UI 只显示短名，不能和 mm 撞车。
        Assert.Equal("µm", Measurement.UnitLabel(DistanceUnit.Um));
        Assert.NotEqual(Measurement.UnitLabel(DistanceUnit.Mm), Measurement.UnitLabel(DistanceUnit.Um));
        // 物理单位默认 2 位小数（与 cm / mm 一致）。
        Assert.Equal("25400.00 µm", Measurement.DistanceLabel(96, DistanceUnit.Um));
    }

    [Fact]
    public void UmIsNotPartOfTheUiCycle()
    {
        // UI 循环仍是 4 种（px / cm / mm / in）——加第 9 种单位不改变工具条按钮的点击次数。
        Assert.DoesNotContain(DistanceUnit.Um, Measurement.UiDistanceUnits);
        Assert.Equal(4, Measurement.UiDistanceUnits.Count);
    }

    // ---------------- 测角类型：内角 / 有向角（v0.5.0） ----------------

    [Fact]
    public void InteriorAngleMatchesTheExistingAngleMethod()
    {
        // AngleType.Interior 的语义必须与 AngleDegrees 完全一致（它就是内角），
        // 否则"补一个重载"就变成了引入第二个真相。
        var cases = new[]
        {
            (new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 10)),      // 直角
            (new Vec2(0, 0), new Vec2(10, 0), new Vec2(-10, 10)),    // 钝角
            (new Vec2(0, 0), new Vec2(10, 0), new Vec2(-10, 0)),     // 平角
            (new Vec2(0, 0), new Vec2(10, 0), new Vec2(20, 0)),      // 共线同向
            (new Vec2(3, 4), new Vec2(9, 4), new Vec2(3, 10)),       // 平移
        };

        foreach (var (vertex, a, b) in cases)
        {
            Assert.Equal(
                Measurement.AngleDegrees(vertex, a, b),
                Measurement.AngleByType(vertex, a, b, AngleType.Interior));
        }
    }

    [Fact]
    public void RightAngleIsNinetyForBothTypes()
    {
        // 直角在没有方向歧义的情形下两种类型都应是 90。
        Assert.Equal(90.0, Measurement.AngleByType(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 10), AngleType.Interior), 1e-9);
        Assert.Equal(90.0, Measurement.AngleByType(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 10), AngleType.Directed), 1e-9);
    }

    [Fact]
    public void DirectedAngleKeepsTheCounterClockwiseQuarterTurn()
    {
        // 从 a=(10,0) 逆时针转到 b=(0,-10)：数学上是 270°（不是 -90°）。
        // 内角只看到 90，有向角必须报告 270 —— 这就是两种类型的全部区别。
        var vertex = new Vec2(0, 0);
        var a = new Vec2(10, 0);
        var b = new Vec2(0, -10);

        Assert.Equal(90.0, Measurement.AngleByType(vertex, a, b, AngleType.Interior), 1e-9);
        Assert.Equal(270.0, Measurement.AngleByType(vertex, a, b, AngleType.Directed), 1e-9);

        // 交换两臂 → 有向角取补（90°），内角不变。
        Assert.Equal(90.0, Measurement.AngleByType(vertex, b, a, AngleType.Directed), 1e-9);
        Assert.Equal(90.0, Measurement.AngleByType(vertex, b, a, AngleType.Interior), 1e-9);
    }

    [Fact]
    public void DirectedAngleIsZeroForCollinearSameDirection()
    {
        // 共线同向：两个类型都是 0。
        Assert.Equal(0.0, Measurement.AngleByType(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(20, 0), AngleType.Interior), 1e-9);
        Assert.Equal(0.0, Measurement.AngleByType(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(20, 0), AngleType.Directed), 1e-9);
        // 共线反向：内角 180，有向角 180（不是 0，也不是 360）。
        Assert.Equal(180.0, Measurement.AngleByType(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(-10, 0), AngleType.Interior), 1e-9);
        Assert.Equal(180.0, Measurement.AngleByType(
            new Vec2(0, 0), new Vec2(10, 0), new Vec2(-10, 0), AngleType.Directed), 1e-9);
    }

    [Fact]
    public void DirectedAngleStaysWithinZeroToThreeSixty()
    {
        // 扫一整圈：值域必须是 [0, 360)，既不能出现负数也不能等于 360（那是 0 的别名）。
        for (var i = 0; i < 360; i++)
        {
            var rad = i * Math.PI / 180.0;
            var deg = Measurement.AngleByType(
                new Vec2(7, 7),
                new Vec2(7 + Math.Cos(0), 7 + Math.Sin(0)),
                new Vec2(7 + Math.Cos(rad), 7 + Math.Sin(rad)),
                AngleType.Directed);
            Assert.InRange(deg, 0.0, 360.0);
            Assert.True(deg < 360.0, $"{i}° 方向算出 {deg}，应严格小于 360");
        }
    }

    [Fact]
    public void DegenerateArmsReturnZeroForBothTypes()
    {
        // 任一臂长度为 0（含 NaN 坐标）→ 0，且不能是 NaN：标签会显示成 "NaN°"。
        foreach (var type in Enum.GetValues<AngleType>())
        {
            var aZero = Measurement.AngleByType(
                new Vec2(0, 0), new Vec2(0, 0), new Vec2(10, 0), type);
            var bZero = Measurement.AngleByType(
                new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 0), type);
            var bothZero = Measurement.AngleByType(
                new Vec2(3, 4), new Vec2(3, 4), new Vec2(3, 4), type);
            var nanArm = Measurement.AngleByType(
                new Vec2(0, 0), new Vec2(double.NaN, 0), new Vec2(10, 0), type);

            Assert.Equal(0.0, aZero);
            Assert.Equal(0.0, bZero);
            Assert.Equal(0.0, bothZero);
            Assert.Equal(0.0, nanArm);
            Assert.False(double.IsNaN(aZero) || double.IsNaN(bZero) ||
                         double.IsNaN(bothZero) || double.IsNaN(nanArm));
        }
    }

    // ---------------- UI 单位循环 ----------------

    [Fact]
    public void UiDistanceUnitCycleOnlyCoversFourUnits()
    {
        // 简报指定：测距 UI 只轮换 px / cm / mm / in，其余 4 种留在完整能力里但不进 UI。
        Assert.Equal(4, Measurement.UiDistanceUnits.Count);
        Assert.Equal(
            new[] { DistanceUnit.Px, DistanceUnit.Cm, DistanceUnit.Mm, DistanceUnit.In },
            Measurement.UiDistanceUnits.ToArray());

        // 走一圈正好回到起点（4 步，而不是 8 步）。
        var u = DistanceUnit.Px;
        var seen = new List<DistanceUnit>();
        for (var i = 0; i < 4; i++) { u = Measurement.NextUiDistanceUnit(u); seen.Add(u); }
        Assert.Equal(
            new[] { DistanceUnit.Cm, DistanceUnit.Mm, DistanceUnit.In, DistanceUnit.Px },
            seen.ToArray());
    }

    /// <summary>点坐标断言（容差 1e-9，坐标都是干净的小数）。</summary>
    private static void AssertPointNear(Vec2 expected, Vec2 actual)
    {
        Assert.Equal(expected.X, actual.X, 1e-9);
        Assert.Equal(expected.Y, actual.Y, 1e-9);
    }
}

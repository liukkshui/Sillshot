namespace Hangline.Core;

/// <summary>测距单位（对应 Snow Shot 的 9 种；v0.5.0 补入 <see cref="Um"/>）。</summary>
public enum DistanceUnit
{
    Px,
    Cm,
    M,
    Km,
    Mm,

    /// <summary>微米：1 mm = 1000 µm，1 in = 25400 µm（v0.5.0 新增，第 9 种）。</summary>
    Um,

    Pt,
    In,
    Ft,
}

/// <summary>测角单位。</summary>
public enum AngleUnit
{
    Degrees,
    Radians,
}

/// <summary>
/// 测角类型：有向角（0~360）还是内角（0~180），对应 Snow Shot 的 Directed/Interior。
///
/// 两者的区别只在**超过 180° 的那半边**：两条臂"之间的夹角"永远取小的那个（内角），
/// 而"从第一条臂转到第二条臂"是有方向的，转了四分之三圈就该读 270° 而不是 90°。
/// 标注里画角度默认用内角；需要表达"这个角是往哪边转的"时才用有向角。
/// </summary>
public enum AngleType
{
    /// <summary>有向角：从 vertex→a 逆时针转到 vertex→b，值域 [0, 360)。</summary>
    Directed,

    /// <summary>内角：两条臂之间较小的那个角，值域 [0, 180]，与 <see cref="Measurement.AngleDegrees"/> 一致。</summary>
    Interior,
}

/// <summary>
/// 标签相对锚点的对齐方式（决定锚点指的是"文字的哪个点"）。
///
/// 有它才能做到"标签不挡线"：横线的标签锚在**底边中点**（文字整块在线之上），
/// 竖线的标签锚在**左边中点**（文字整块在线右侧），角的标签锚在**中心**（压在角平分线上）。
/// </summary>
public enum LabelAnchorAlign
{
    /// <summary>锚点 = 文字包围盒的底边中点。</summary>
    BottomCenter,

    /// <summary>锚点 = 文字包围盒的左边中点。</summary>
    LeftCenter,

    /// <summary>锚点 = 文字包围盒的中心。</summary>
    Center,
}

/// <summary>一个标签锚点：坐标（原图像素）+ 对齐方式。</summary>
public readonly record struct LabelAnchor(Vec2 Position, LabelAnchorAlign Align);

/// <summary>
/// 测距 / 测角的纯逻辑（v0.4.1 Task 9）：单位换算、标签文案、夹角、标签锚点。
///
/// **不引 WPF**，可脱离 UI 单测；编辑器 UI 层拿到数值与锚点后只负责绘制。
///
/// 换算基准固定 **96 DPI**（1 in = 96 px）。注意两个方向的语义区别：
/// <see cref="Convert"/> 的入参是像素、出参是目标单位（<c>Convert(96, In) == 1</c>）；
/// <see cref="PixelsPerUnit"/> 反过来问「1 个单位等于多少像素」（1 cm ≈ 37.795 px）。
/// 简报里那张表给的是「1 px = ? 单位」，正是 <see cref="Convert"/> 的口径。
/// </summary>
public static class Measurement
{
    /// <summary>换算基准：1 英寸 = 96 像素。</summary>
    public const double Dpi = 96;

    /// <summary>1 英寸 = 12 英尺的倒数关系（1 ft = 12 in）。</summary>
    private const double InchesPerFoot = 12;

    /// <summary>1 英寸 = 2.54 厘米。</summary>
    private const double CmPerInch = 2.54;

    /// <summary>1 厘米 = 10 毫米。</summary>
    private const double MmPerCm = 10;

    /// <summary>1 毫米 = 1000 微米（v0.5.0 新增的 <see cref="DistanceUnit.Um"/> 用它）。</summary>
    private const double UmPerMm = 1000;

    /// <summary>1 米 = 100 厘米。</summary>
    private const double CmPerM = 100;

    /// <summary>1 千米 = 1000 米。</summary>
    private const double MPerKm = 1000;

    /// <summary>1 点（PostScript point）= 1/72 英寸。</summary>
    private const double PointsPerInch = 72;

    /// <summary>测距标签离开线段的距离（DIP）。</summary>
    public const double DistanceLabelGap = 14;

    /// <summary>测角标签离开顶点的距离（DIP）。</summary>
    public const double AngleLabelRadius = 40;

    /// <summary>
    /// 测距 UI 只轮换这 4 种单位（px / cm / mm / in）。
    ///
    /// 其余 5 种（m / km / µm / pt / ft）留在 <see cref="Convert"/> / <see cref="DistanceLabel"/>
    /// 的完整能力里但**不进 UI**——工具条只有一个循环按钮，塞 9 种要连点 8 次才回来，
    /// 而这 5 种在截图量尺寸的场景里几乎用不到（简报指定的取舍）。
    /// </summary>
    public static readonly IReadOnlyList<DistanceUnit> UiDistanceUnits = new[]
    {
        DistanceUnit.Px,
        DistanceUnit.Cm,
        DistanceUnit.Mm,
        DistanceUnit.In,
    };

    /// <summary>1 个单位等于多少像素（<see cref="Convert"/> 的倒数方向）。</summary>
    public static double PixelsPerUnit(DistanceUnit unit) => unit switch
    {
        DistanceUnit.Px => 1.0,
        DistanceUnit.In => Dpi,                                                  // 96
        DistanceUnit.Pt => Dpi / PointsPerInch,                                  // 96/72 = 4/3
        DistanceUnit.Ft => Dpi * InchesPerFoot,                                  // 96×12 = 1152

        // 公制：先换算成「1 个单位 = 多少厘米」，再乘上「1 厘米 = 多少像素」（96/2.54）。
        // 方向很容易写反（写成 96/(2.54×100) 会得到 0.378 而不是 3779.5），
        // 所以统一走 CmPerUnit 这一个中间量，乘法只有一处。
        DistanceUnit.Cm => CmPerUnit(DistanceUnit.Cm) * Dpi / CmPerInch,          // 96/2.54
        DistanceUnit.Mm => CmPerUnit(DistanceUnit.Mm) * Dpi / CmPerInch,          // 96/25.4
        DistanceUnit.Um => CmPerUnit(DistanceUnit.Um) * Dpi / CmPerInch,          // 96/25400
        DistanceUnit.M => CmPerUnit(DistanceUnit.M) * Dpi / CmPerInch,            // 9600/2.54
        DistanceUnit.Km => CmPerUnit(DistanceUnit.Km) * Dpi / CmPerInch,          // 9600000/2.54
        _ => 1.0,
    };

    /// <summary>1 个公制单位 = 多少厘米（英制不参与，单独算）。</summary>
    private static double CmPerUnit(DistanceUnit unit) => unit switch
    {
        DistanceUnit.Cm => 1.0,
        DistanceUnit.Mm => 1.0 / MmPerCm,                    // 0.1
        DistanceUnit.Um => 1.0 / (MmPerCm * UmPerMm),        // 1e-4 厘米（1 µm = 0.0001 cm）
        DistanceUnit.M => CmPerM,                            // 100
        DistanceUnit.Km => CmPerM * MPerKm,                  // 100000
        _ => 1.0,
    };

    /// <summary>
    /// 像素长度换算成目标单位。以 **96 DPI** 为基准（1 in = 96 px）。
    /// </summary>
    public static double Convert(double px, DistanceUnit unit)
    {
        // NaN / 无穷大不该被换算成一个看着像真数值的标签（Infinity / 0 都会骗人）。
        if (!double.IsFinite(px)) return 0;

        var perUnit = PixelsPerUnit(unit);
        if (!(perUnit > 0)) return 0;
        return px / perUnit;
    }

    /// <summary>两个点之间的像素距离。</summary>
    public static double Distance(Vec2 a, Vec2 b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        // NaN 参与比较恒为 false，用 !(…>=0) 才拦得住。
        var d = Math.Sqrt(dx * dx + dy * dy);
        return double.IsFinite(d) ? d : 0;
    }

    /// <summary>单位的中文短名（`px / cm / m / km / mm / µm / pt / in / ft`）。</summary>
    public static string UnitLabel(DistanceUnit unit) => unit switch
    {
        DistanceUnit.Px => "px",
        DistanceUnit.Cm => "cm",
        DistanceUnit.M => "m",
        DistanceUnit.Km => "km",
        DistanceUnit.Mm => "mm",
        DistanceUnit.Um => "µm",
        DistanceUnit.Pt => "pt",
        DistanceUnit.In => "in",
        DistanceUnit.Ft => "ft",
        _ => "px",
    };

    /// <summary>
    /// 格式化测距标签，例：`"152 px"`、`"4.02 cm"`。
    /// <paramref name="decimals"/> 用 -1 表示「px 取 0 位、其它取 2 位」的默认策略。
    ///
    /// 用**不变文化**格式化：中文 Windows 的小数点就是「.」，但别让别的区域设置
    /// 把标签变成「2,54 cm」——这种字符串会被用户直接复制到文档里。
    /// </summary>
    public static string DistanceLabel(double px, DistanceUnit unit, int decimals = -1)
    {
        var digits = decimals >= 0 ? decimals : (unit == DistanceUnit.Px ? 0 : 2);
        var value = Convert(px, unit);
        return string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{{0:F{digits}}} {UnitLabel(unit)}", value);
    }

    /// <summary>
    /// 三点夹角（度）：<paramref name="vertex"/> 是顶点，返回 0~180。
    /// 任一臂长度为 0 时返回 0（不产生 NaN）。
    /// </summary>
    public static double AngleDegrees(Vec2 vertex, Vec2 a, Vec2 b)
    {
        var ax = a.X - vertex.X;
        var ay = a.Y - vertex.Y;
        var bx = b.X - vertex.X;
        var by = b.Y - vertex.Y;

        // 任一坐标非有限（NaN/Inf）时，atan2 会给出 NaN，标签就成了「NaN°」。
        if (!double.IsFinite(ax) || !double.IsFinite(ay) ||
            !double.IsFinite(bx) || !double.IsFinite(by)) return 0;

        var lenA = Math.Sqrt(ax * ax + ay * ay);
        var lenB = Math.Sqrt(bx * bx + by * by);
        // 零臂在数学上夹角未定义，约定返回 0（简报要求：不产生 NaN）。
        if (lenA < 1e-9 || lenB < 1e-9) return 0;

        // 两臂方向（弧度）之差取绝对值。
        var thetaA = Math.Atan2(ay, ax);
        var thetaB = Math.Atan2(by, bx);
        var degrees = Math.Abs(thetaA - thetaB) * 180.0 / Math.PI;

        // atan2 的值域是 (-π, π]，差值最大 2π（=360°）：
        // 大于 180° 的那个方向取补角，夹角才是"两条臂之间的那个角"。
        if (degrees > 180.0) degrees = 360.0 - degrees;

        // 简报的硬性要求：浮点误差可能算出 180.0000001，
        // 不夹会造出「180.1°」这种荒谬标签。
        return Math.Clamp(degrees, 0.0, 180.0);
    }

    /// <summary>
    /// 按类型计算三点夹角（v0.5.0）。
    ///
    /// <see cref="AngleType.Interior"/> 与 <see cref="AngleDegrees"/> 完全一致（0~180 的内角）；
    /// <see cref="AngleType.Directed"/> 返回从 <paramref name="a"/> 到 <paramref name="b"/>
    /// 的**逆时针有向角**，范围 [0, 360)。
    ///
    /// 对应 Snow Shot 的 <c>SnowCanvasAngleType{ Directed, Interior }</c>。
    /// </summary>
    public static double AngleByType(Vec2 vertex, Vec2 a, Vec2 b, AngleType type)
    {
        if (type == AngleType.Interior) return AngleDegrees(vertex, a, b);

        var ax = a.X - vertex.X;
        var ay = a.Y - vertex.Y;
        var bx = b.X - vertex.X;
        var by = b.Y - vertex.Y;

        if (!double.IsFinite(ax) || !double.IsFinite(ay) ||
            !double.IsFinite(bx) || !double.IsFinite(by)) return 0;

        var lenA = Math.Sqrt(ax * ax + ay * ay);
        var lenB = Math.Sqrt(bx * bx + by * by);
        if (lenA < 1e-9 || lenB < 1e-9) return 0;

        // 有向角 = 从第一条臂「转到」第二条臂的角度：thetaB − thetaA。
        // 差值取反（thetaA − thetaB）会得到"反方向转过去"的角度——直角时两者都是 90
        // 看不出差别，但转四分之三圈时一个给 270、一个给 90，语义完全不同。
        var thetaA = Math.Atan2(ay, ax);
        var thetaB = Math.Atan2(by, bx);
        var degrees = (thetaB - thetaA) * 180.0 / Math.PI;

        // 归一化到 [0, 360)
        degrees %= 360.0;
        if (degrees < 0) degrees += 360.0;

        // 浮点误差可能得到 360.0（例如 359.99999999999994 加不上去、或正好 360），
        // 收回到 0：360° 与 0° 是同一个方向，值域上只能留一个。
        if (degrees >= 360.0) degrees = 0;
        return degrees;
    }

    /// <summary>格式化角度标签，例：`"90.0°"`、`"1.57 rad"`。</summary>
    public static string AngleLabel(double degrees, AngleUnit unit, int decimals = 1)
    {
        // 非有限值统一显示成 0，避免「NaN°」出现在图上。
        if (!double.IsFinite(degrees)) degrees = 0;
        var digits = Math.Max(0, decimals);

        if (unit == AngleUnit.Radians)
        {
            var rad = degrees * Math.PI / 180.0;
            return string.Format(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{{0:F{digits}}} rad", rad);
        }

        return string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            $"{{0:F{digits}}}°", degrees);
    }

    /// <summary>
    /// 测距标签的锚点：线段中点**上方 14 DIP**（<see cref="LabelAnchorAlign.BottomCenter"/>）；
    /// 线段比 45° 更陡（<c>|dx| &lt; |dy|</c>）时改放**右侧 14 DIP**
    /// （<see cref="LabelAnchorAlign.LeftCenter"/>）。
    ///
    /// 为什么用陡峭程度而不是"是否严格竖直"当判据：严格竖直时把标签放在中点上方的
    /// 结果是**标签正好压在线的上半段**，一样挡线；只要比 45° 更陡，上方就开始没地方了。
    /// 45° 是个干净的分界（斜率和它的倒数相等），不必再引入额外的魔数。
    /// </summary>
    public static LabelAnchor DistanceLabelAnchor(Vec2 from, Vec2 to)
    {
        var mid = new Vec2((from.X + to.X) / 2, (from.Y + to.Y) / 2);
        var dx = to.X - from.X;
        var dy = to.Y - from.Y;

        // 退化线段（两端点重合 / 含 NaN）：放在中点中心，至少标签还在图上。
        if (!double.IsFinite(mid.X) || !double.IsFinite(mid.Y) ||
            !double.IsFinite(dx) || !double.IsFinite(dy)) 
        {
            return new LabelAnchor(mid, LabelAnchorAlign.Center);
        }

        if (Math.Abs(dx) < Math.Abs(dy))
        {
            // 陡峭/竖直：放右侧（屏幕坐标 y 向下，+X 就是视觉右侧）。
            return new LabelAnchor(
                new Vec2(mid.X + DistanceLabelGap, mid.Y),
                LabelAnchorAlign.LeftCenter);
        }

        // 平缓/水平：放上方（屏幕坐标 y 向下，-Y 就是视觉上方）。
        return new LabelAnchor(
            new Vec2(mid.X, mid.Y - DistanceLabelGap),
            LabelAnchorAlign.BottomCenter);
    }

    /// <summary>
    /// 测角标签的锚点：角平分线方向、距顶点 40 DIP（<see cref="LabelAnchorAlign.Center"/>）。
    ///
    /// 两臂单位向量相加就是角平分线方向（两个向量的模相等，所以和的方向正好平分夹角）。
    /// 180° 时它们相加为 0，方向未定义——此时取第一臂的垂线方向，标签仍落在 40 DIP 处。
    /// 任一臂长度为 0 时退回顶点中心，**不产生 NaN**。
    /// </summary>
    public static LabelAnchor AngleLabelAnchor(Vec2 vertex, Vec2 a, Vec2 b)
    {
        var ax = a.X - vertex.X;
        var ay = a.Y - vertex.Y;
        var bx = b.X - vertex.X;
        var by = b.Y - vertex.Y;

        if (!double.IsFinite(vertex.X) || !double.IsFinite(vertex.Y) ||
            !double.IsFinite(ax) || !double.IsFinite(ay) ||
            !double.IsFinite(bx) || !double.IsFinite(by))
        {
            return new LabelAnchor(vertex, LabelAnchorAlign.Center);
        }

        var lenA = Math.Sqrt(ax * ax + ay * ay);
        var lenB = Math.Sqrt(bx * bx + by * by);
        if (lenA < 1e-9 || lenB < 1e-9)
        {
            return new LabelAnchor(vertex, LabelAnchorAlign.Center);
        }

        // 单位向量之和 = 角平分线方向（长度 = 2cos(半角)）。
        var ux = ax / lenA + bx / lenB;
        var uy = ay / lenA + by / lenB;
        var sum = Math.Sqrt(ux * ux + uy * uy);

        if (sum < 1e-9)
        {
            // 180°（两条臂正好反向）：和向量为 0，取第一臂逆时针 90° 的垂线。
            ux = -ay / lenA;
            uy = ax / lenA;
            sum = 1.0;
        }

        return new LabelAnchor(
            new Vec2(
                vertex.X + ux / sum * AngleLabelRadius,
                vertex.Y + uy / sum * AngleLabelRadius),
            LabelAnchorAlign.Center);
    }

    /// <summary>测距单位循环的下一个（UI 按钮用；只走 <see cref="UiDistanceUnits"/> 这 4 种）。</summary>
    public static DistanceUnit NextUiDistanceUnit(DistanceUnit current)
    {
        var idx = UiDistanceUnits.ToList().IndexOf(current);
        // current 不在 UI 循环里（例如内部用 m / pt 造出来的标注）：从头开始。
        if (idx < 0) return UiDistanceUnits[0];
        return UiDistanceUnits[(idx + 1) % UiDistanceUnits.Count];
    }

    /// <summary>
    /// 按对齐方式算出文字包围盒的**左上角**（<see cref="LabelAnchor"/> 只告诉锚点在哪 +
    /// 锚点指的是文字的哪个点，真正落笔还得减掉半个文字尺寸）。
    ///
    /// 纯几何、可单测：三种对齐各一条断言就能钉死，UI 层不必各自猜偏移。
    /// </summary>
    public static Vec2 LabelTopLeft(LabelAnchor anchor, double width, double height)
    {
        var w = double.IsFinite(width) ? Math.Max(0, width) : 0;
        var h = double.IsFinite(height) ? Math.Max(0, height) : 0;

        return anchor.Align switch
        {
            // 锚点是底边中点：横向居中、纵向上移整个高度。
            LabelAnchorAlign.BottomCenter =>
                new Vec2(anchor.Position.X - w / 2, anchor.Position.Y - h),
            // 锚点是左边中点：横向贴锚点、纵向居中。
            LabelAnchorAlign.LeftCenter =>
                new Vec2(anchor.Position.X, anchor.Position.Y - h / 2),
            // 中心：两个方向都居中。
            _ => new Vec2(anchor.Position.X - w / 2, anchor.Position.Y - h / 2),
        };
    }
}

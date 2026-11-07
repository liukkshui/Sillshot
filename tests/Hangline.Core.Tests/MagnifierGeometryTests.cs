using Hangline.Core;
using Xunit;

/// <summary>
/// Task 10：放大镜的采样映射（纯逻辑）。
///
/// 这里钉死「几何关系」而不是像素：源矩形必须是目标按 factor 缩小的区域、两者同心、
/// factor 夹在 [1.2, 8.0]、退化时 <c>Factor == 0</c> 让调用方跳过。
/// 真正的像素放大效果由 <c>MagnifierProbeTests</c> 用色块图验证。
/// </summary>
public class MagnifierGeometryTests
{
    private const int W = 800;
    private const int H = 600;

    [Fact]
    public void SourceIsSmallerThanTargetByFactor()
    {
        var m = MagnifierGeometry.FromCenter(300, 200, 60, 3.0, W, H);

        Assert.Equal(120.0, m.Target.Width, 6);   // 目标边长 = 2 × 半径
        Assert.Equal(120.0, m.Target.Height, 6);
        Assert.Equal(40.0, m.Source.Width, 6);    // 源 = 目标 / factor
        Assert.Equal(40.0, m.Source.Height, 6);
        Assert.Equal(3.0, m.Factor, 9);
        Assert.Equal(m.Target.Width / m.Factor, m.Source.Width, 6);
        Assert.Equal(m.Target.Height / m.Factor, m.Source.Height, 6);
    }

    [Fact]
    public void BothCenteredOnSamePoint()
    {
        var m = MagnifierGeometry.FromCenter(310, 210, 60, 2.5, W, H);

        Assert.Equal(CenterX(m.Target), CenterX(m.Source), 6);
        Assert.Equal(CenterY(m.Target), CenterY(m.Source), 6);
    }

    /// <summary>CenterX（Rect2 没有这个属性，测试里自己算一遍）。</summary>
    private static double CenterX(Rect2 r) => r.X + r.Width / 2;

    /// <summary>CenterY。</summary>
    private static double CenterY(Rect2 r) => r.Y + r.Height / 2;

    /// <summary>Right（不含）。</summary>
    private static double Right(Rect2 r) => r.X + r.Width;

    /// <summary>Bottom。</summary>
    private static double Bottom(Rect2 r) => r.Y + r.Height;

    [Fact]
    public void FactorIsClamped()
    {
        var tooSmall = MagnifierGeometry.FromCenter(300, 200, 60, 1.0, W, H);
        Assert.Equal(MagnifierGeometry.MinFactor, tooSmall.Factor, 9);

        var tooBig = MagnifierGeometry.FromCenter(300, 200, 60, 20.0, W, H);
        Assert.Equal(MagnifierGeometry.MaxFactor, tooBig.Factor, 9);

        // NaN 归到下限：让 NaN 一路传进裁剪算式是最坏的选择。
        var nan = MagnifierGeometry.FromCenter(300, 200, 60, double.NaN, W, H);
        Assert.Equal(MagnifierGeometry.MinFactor, nan.Factor, 9);
    }

    [Fact]
    public void ToSourceMapsTargetCenterToSourceCenter()
    {
        var m = MagnifierGeometry.FromCenter(300, 200, 60, 4.0, W, H);
        var p = MagnifierGeometry.ToSource(m, CenterX(m.Target), CenterY(m.Target));

        Assert.Equal(CenterX(m.Source), p.X, 6);
        Assert.Equal(CenterY(m.Source), p.Y, 6);
    }

    [Fact]
    public void ToSourceMapsTargetCornerToSourceCorner()
    {
        var m = MagnifierGeometry.FromCenter(300, 200, 60, 4.0, W, H);

        var topLeft = MagnifierGeometry.ToSource(m, m.Target.X, m.Target.Y);
        Assert.Equal(m.Source.X, topLeft.X, 6);
        Assert.Equal(m.Source.Y, topLeft.Y, 6);

        var bottomRight = MagnifierGeometry.ToSource(m, Right(m.Target), Bottom(m.Target));
        Assert.Equal(Right(m.Source), bottomRight.X, 6);
        Assert.Equal(Bottom(m.Source), bottomRight.Y, 6);
    }

    /// <summary>
    /// 目标矩形完全落在图像之外（圆心远在图外、半径没盖到图）→ 退化。
    /// 调用方据此跳过，绝不画 0 尺寸或越界的东西。
    /// </summary>
    [Fact]
    public void DegenerateWhenTargetExceedsImage()
    {
        var map = MagnifierGeometry.FromCenter(-500, -500, 60, 2.0, W, H);

        Assert.Equal(0.0, map.Factor);
        Assert.False(map.Source.Width > 0);

        // 半径 <= 0 / 图尺寸 <= 0 同样是退化，不能靠调用方自己判断。
        Assert.Equal(0.0, MagnifierGeometry.FromCenter(300, 200, 0, 2.0, W, H).Factor);
        Assert.Equal(0.0, MagnifierGeometry.FromCenter(300, 200, -5, 2.0, W, H).Factor);
        Assert.Equal(0.0, MagnifierGeometry.FromCenter(300, 200, 60, 2.0, 0, 0).Factor);
    }

    [Fact]
    public void LeaderLineStartsAtCircleEdge()
    {
        var m = MagnifierGeometry.FromCenter(300, 200, 60, 2.0, W, H);
        var line = MagnifierGeometry.LeaderLine(m, 520, 200);

        Assert.Equal(2, line.Count);                       // 起点 + 终点

        var r = Math.Min(m.Target.Width, m.Target.Height) / 2;
        var dx = line[0].X - CenterX(m.Target);
        var dy = line[0].Y - CenterY(m.Target);
        var dist = Math.Sqrt(dx * dx + dy * dy);
        Assert.Equal(r, dist, 6);                          // 起点正好在圆上

        // 终点就是引线指向的原始位置。
        Assert.Equal(520.0, line[1].X, 6);
        Assert.Equal(200.0, line[1].Y, 6);
    }

    [Fact]
    public void LeaderLineIsEmptyWhenOriginInsideCircle()
    {
        var m = MagnifierGeometry.FromCenter(300, 200, 60, 2.0, W, H);

        // 原始位置就在镜片里：没有"指出去"的必要，返回空（不画引线）。
        Assert.Empty(MagnifierGeometry.LeaderLine(m, 310, 210));
    }

    /// <summary>
    /// 崩溃风险点（简报点名）：<c>CroppedBitmap</c> 的矩形必须完全落在图内。
    /// 这里断言 Core 给出的整数源矩形永远合法：宽高 >= 1 且四边都在 [0, 图宽/高] 内。
    /// </summary>
    [Fact]
    public void IntegerSourceRectAlwaysFitsInsideImage()
    {
        // 贴着四条边、四个角、以及各种半径/倍数 —— 凡是未退化的映射都要合法。
        var centers = new[]
        {
            (0.0, 0.0), (W - 1.0, 0.0), (0.0, H - 1.0), (W - 1.0, H - 1.0),
            (W / 2.0, 0.5), (0.5, H / 2.0), (W / 2.0, H - 0.5), (W - 0.5, H / 2.0),
        };
        foreach (var (cx, cy) in centers)
        {
            foreach (var radius in new[] { 1.0, 10.0, 60.0, 400.0 })
            {
                foreach (var factor in new[] { 1.2, 2.0, 8.0 })
                {
                    var m = MagnifierGeometry.FromCenter(cx, cy, radius, factor, W, H);
                    if (m.Factor <= 0) continue;   // 退化映射不画，自然不需要矩形

                    var r = MagnifierGeometry.IntegerSourceRect(m, W, H);
                    Assert.True(r.Width >= 1, $"宽必须 >=1：center=({cx},{cy}) r={radius} f={factor} w={r.Width}");
                    Assert.True(r.Height >= 1, $"高必须 >=1：center=({cx},{cy}) r={radius} f={factor} h={r.Height}");
                    Assert.True(r.X >= 0 && r.Y >= 0, $"左上越界：{r.X},{r.Y}");
                    Assert.True(r.X + r.Width <= W, $"右边越界：{r.X}+{r.Width} > {W}");
                    Assert.True(r.Y + r.Height <= H, $"下边越界：{r.Y}+{r.Height} > {H}");
                }
            }
        }
    }

    /// <summary>
    /// 靠近边界时**目标先被裁**（裁成矩形），源仍以裁剪后目标的中心为中心，
    /// 且源的宽高比与目标严格一致（否则采样会斜）。
    /// </summary>
    [Fact]
    public void SourceStaysCenteredOnClippedTargetNearImageBorder()
    {
        var m = MagnifierGeometry.FromCenter(30, 200, 60, 2.0, W, H);

        // 目标 [0, 90] × [140, 260]：左侧被裁，中心 x = 45（不再等于圆心 30）。
        Assert.Equal(0.0, m.Target.X, 6);
        Assert.Equal(90.0, m.Target.Width, 6);
        Assert.Equal(45.0, CenterX(m.Target), 6);

        // 源跟着裁剪后的目标走：同心、比例一致、完全在图内。
        Assert.Equal(CenterX(m.Target), CenterX(m.Source), 6);
        Assert.Equal(CenterY(m.Target), CenterY(m.Source), 6);
        Assert.Equal(m.Target.Width / m.Target.Height, m.Source.Width / m.Source.Height, 9);
        Assert.True(m.Source.X >= 0 && Right(m.Source) <= W, $"源左右越界：{m.Source.X}..{Right(m.Source)}");
        Assert.True(m.Source.Y >= 0 && Bottom(m.Source) <= H, $"源上下越界：{m.Source.Y}..{Bottom(m.Source)}");
    }
}

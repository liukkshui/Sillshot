using Hangline.Core;
using Xunit;

/// <summary>
/// 手绘笔触（v0.5.0 阶段一）：三种风格的重采样语义。
///
/// 三种风格的**点数契约**是这里的主要守卫：
/// - <see cref="StrokeRenderingStyle.Architect"/> 直线化 → 点数明显变少；
/// - <see cref="StrokeRenderingStyle.Artist"/> 平滑 → 点数不变，只挪位置；
/// - <see cref="StrokeRenderingStyle.Cartoonist"/> 抖动 → 点数不变。
///
/// 还有一条贯穿三种风格的硬性要求：**确定性**。同样的输入必须得到逐位相同的输出，
/// 否则同一笔画每帧重绘都会抖一下（用户看到的是画面在抽搐，不是手绘）。
/// </summary>
public class BrushStrokeTests
{
    // ---------------- Architect：直线化 --------------

    [Fact]
    public void ArchitectSignificantlyReducesPointCount()
    {
        // 50 个点沿一条近似直线前进，y 上带 ±0.3 的采样抖动。
        // 笔宽 4 → 容差 0.6 > 0.3，抖动全在容差内，整条轨迹应该塌成首尾两点。
        var points = BuildJitteredLine(count: 50, amplitude: 0.3);

        var output = BrushStroke.Render(points, StrokeRenderingStyle.Architect, strokeWidth: 4);

        Assert.True(output.Count < 20, $"{points.Count} 点简化后只剩 {output.Count} 点，应明显少于 20");
        // 直线化至少要去掉绝大部分点，否则"更直的线段"这个语义没实现。
        Assert.True(output.Count < points.Count / 2, $"简化后 {output.Count} 点，应不到输入的一半");
    }

    [Fact]
    public void ArchitectKeepsTheTwoEndpoints()
    {
        // 首尾点必须原样保留：它们是笔画真正落笔/抬笔的位置，丢了笔画就会缩水。
        var points = BuildJitteredLine(count: 50, amplitude: 0.3);

        var output = BrushStroke.Render(points, StrokeRenderingStyle.Architect, strokeWidth: 4);

        Assert.Equal(points[0], output[0]);
        Assert.Equal(points[^1], output[^1]);
    }

    [Fact]
    public void ArchitectToleranceScalesWithStrokeWidth()
    {
        // 容差与笔宽成正比：同样的轨迹，粗笔（容差大）简化得更狠，细笔保留更多细节。
        var points = BuildWavyLine(count: 60, amplitude: 2.0);

        var thin = BrushStroke.Render(points, StrokeRenderingStyle.Architect, strokeWidth: 1);
        var thick = BrushStroke.Render(points, StrokeRenderingStyle.Architect, strokeWidth: 8);

        Assert.True(thick.Count <= thin.Count,
            $"粗笔 {thick.Count} 点应不多于细笔 {thin.Count} 点（容差随笔宽增大）");
        // 无论多狠，首尾都还在。
        Assert.Equal(points[0], thick[0]);
        Assert.Equal(points[^1], thick[^1]);
    }

    // ---------------- Artist：平滑 --------------

    [Fact]
    public void ArtistKeepsPointCountAndFlattensTheJitter()
    {
        // 高频抖动（每步 ±3 px 的锯齿）：相邻点距离忽大忽小。
        // 平滑后点数不变，但距离的方差应显著下降 —— 这正是"去抖动、保形状"的量化指标。
        var points = BuildSawtooth(count: 40, amplitude: 3.0, omega: 2.1);

        var output = BrushStroke.Render(points, StrokeRenderingStyle.Artist, strokeWidth: 4);

        Assert.Equal(points.Count, output.Count);

        var before = NeighbourDistanceVariance(points);
        var after = NeighbourDistanceVariance(output);

        Assert.True(after < before,
            $"平滑后相邻点距离方差 {after:F6} 应小于平滑前的 {before:F6}");
        // 首尾点不动：形状的整体起止位置不变。
        Assert.Equal(points[0], output[0]);
        Assert.Equal(points[^1], output[^1]);
    }

    [Fact]
    public void ArtistKeepsTheOverallShape()
    {
        // 平滑不是"压平"：所有点只能落在原始点附近（这里限制在几像素内），
        // 否则用户画的大弧线会被抹成一条直线。
        var points = BuildSawtooth(count: 40, amplitude: 3.0, omega: 2.1);

        var output = BrushStroke.Render(points, StrokeRenderingStyle.Artist, strokeWidth: 4);

        for (var i = 0; i < points.Count; i++)
        {
            var drift = Measurement.Distance(points[i], output[i]);
            // 理论上界：|prev + next − 2·curr| / 4 ≤ (|prev−curr| + |next−curr|) / 4 ≤ 振幅。
            // 这里留 3.5（而不是 3.0）是给浮点边界留余量，不是放宽语义——仍然是"几个像素内"。
            Assert.True(drift <= 3.5, $"第 {i} 点偏移 {drift:F3} px，超出允许范围");
        }
    }

    // ---------------- Cartoonist：抖动 ----------------

    [Fact]
    public void CartoonistKeepsPointCountAndIsDeterministic()
    {
        // 抖动是用固定公式按点序号算出来的，不是 Random —— 两次调用必须逐点相同，
        // 否则每次重绘笔画都在跳。
        var points = BuildJitteredLine(count: 30, amplitude: 0.5);

        var first = BrushStroke.Render(points, StrokeRenderingStyle.Cartoonist, strokeWidth: 5);
        var second = BrushStroke.Render(points, StrokeRenderingStyle.Cartoonist, strokeWidth: 5);

        Assert.Equal(points.Count, first.Count);
        Assert.Equal(first.Count, second.Count);
        for (var i = 0; i < first.Count; i++)
        {
            // 逐位相同（不是"近似相同"）：确定性是硬契约。
            Assert.Equal(first[i], second[i]);
        }
    }

    [Fact]
    public void CartoonistActuallyOffsetsPoints()
    {
        // 幅度 = 笔宽 × 0.2 = 1.0 px：中间点必须被推动，否则"手绘感"无从谈起。
        var points = BuildJitteredLine(count: 30, amplitude: 0.0);

        var output = BrushStroke.Render(points, StrokeRenderingStyle.Cartoonist, strokeWidth: 5);

        var moved = 0;
        for (var i = 0; i < points.Count; i++)
        {
            if (Measurement.Distance(points[i], output[i]) > 1e-9) moved++;
        }
        Assert.True(moved > points.Count / 2, $"只有 {moved} 个点被抖动，应覆盖大部分点");

        // 抖动幅度受笔宽约束（0.2 × 笔宽，留一点余量给两轴合成）。
        for (var i = 0; i < points.Count; i++)
        {
            var offset = Measurement.Distance(points[i], output[i]);
            Assert.True(offset <= 5 * 0.2 * Math.Sqrt(2) + 1e-9, $"第 {i} 点偏移 {offset:F3} px 超出抖动幅度");
        }
    }

    // ---------------- 退化输入 ----------------

    [Fact]
    public void EmptyAndSinglePointInputsAreSafe()
    {
        var empty = Array.Empty<Vec2>();
        var single = new[] { new Vec2(3, 4) };

        foreach (var style in Enum.GetValues<StrokeRenderingStyle>())
        {
            Assert.Empty(BrushStroke.Render(empty, style, 4));

            var one = BrushStroke.Render(single, style, 4);
            Assert.Single(one);
            Assert.Equal(single[0], one[0]);

            // 不能返回 null（调用方直接 foreach / Count）。
            Assert.NotNull(BrushStroke.Render(single, style, 4));
        }
    }

    [Fact]
    public void TwoPointInputIsPassedThroughByEveryStyle()
    {
        // 只有两个点时没有"中间点"可简化/平滑/抖动，三种风格都应原样返回。
        var points = new[] { new Vec2(0, 0), new Vec2(10, 10) };

        foreach (var style in Enum.GetValues<StrokeRenderingStyle>())
        {
            var output = BrushStroke.Render(points, style, 4);
            Assert.Equal(points, output);
        }
    }

    [Fact]
    public void InputIsNotModified()
    {
        // 返回新列表、且不动入参：UI 层可能同时拿着原始轨迹做别的绘制。
        var points = BuildSawtooth(count: 20, amplitude: 3.0, omega: 2.1);
        var snapshot = points.ToArray();

        foreach (var style in Enum.GetValues<StrokeRenderingStyle>())
        {
            var output = BrushStroke.Render(points, style, 4);
            Assert.NotSame(points, output);
        }

        Assert.Equal(snapshot, points);
    }

    [Fact]
    public void DegenerateStrokeWidthDoesNotThrow()
    {
        // 笔宽为 0 / 负数 / NaN 时按 1.0 兜底：容差和抖动幅度都得是有限值。
        var points = BuildJitteredLine(count: 20, amplitude: 0.2);

        foreach (var width in new[] { 0.0, -3.0, double.NaN, double.PositiveInfinity })
        {
            foreach (var style in Enum.GetValues<StrokeRenderingStyle>())
            {
                var output = BrushStroke.Render(points, style, width);
                Assert.NotEmpty(output);
                Assert.All(output, p =>
                {
                    Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y),
                        $"笔宽 {width} 的 {style} 输出出现非有限坐标 ({p.X}, {p.Y})");
                });
            }
        }
    }

    // ---------------- 测试数据构造 --------------

    /// <summary>沿 x 轴均匀前进、y 上带正弦抖动的近似直线。</summary>
    private static IReadOnlyList<Vec2> BuildJitteredLine(int count, double amplitude)
    {
        var points = new List<Vec2>(count);
        for (var i = 0; i < count; i++)
        {
            points.Add(new Vec2(i * 10.0, amplitude * Math.Sin(i * 1.1)));
        }
        return points;
    }

    /// <summary>低频大弧线（振幅明显超出简化容差，用来验证"简化不是无脑丢点"）。</summary>
    private static IReadOnlyList<Vec2> BuildWavyLine(int count, double amplitude)
    {
        var points = new List<Vec2>(count);
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)(count - 1);
            points.Add(new Vec2(i * 8.0, amplitude * Math.Sin(t * Math.PI * 2)));
        }
        return points;
    }

    /// <summary>高频锯齿：x 均匀前进，y = amplitude × sin(i × omega)，omega 取高频。</summary>
    private static IReadOnlyList<Vec2> BuildSawtooth(int count, double amplitude, double omega)
    {
        var points = new List<Vec2>(count);
        for (var i = 0; i < count; i++)
        {
            points.Add(new Vec2(i * 10.0, amplitude * Math.Sin(i * omega)));
        }
        return points;
    }

    /// <summary>相邻点距离的方差（平滑效果的量纲：抖动越小，距离越均匀）。</summary>
    private static double NeighbourDistanceVariance(IReadOnlyList<Vec2> points)
    {
        if (points.Count < 2) return 0;

        var distances = new double[points.Count - 1];
        for (var i = 1; i < points.Count; i++)
        {
            distances[i - 1] = Measurement.Distance(points[i - 1], points[i]);
        }

        var mean = distances.Average();
        return distances.Sum(d => (d - mean) * (d - mean)) / distances.Length;
    }
}

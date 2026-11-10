namespace Hangline.Core;

/// <summary>手绘笔触渲染风格，对应 Snow Shot 的 SnowCanvasStrokeRenderingStyle。</summary>
public enum StrokeRenderingStyle
{
    /// <summary>建筑师：把采样点简化成更直的线段（Douglas-Peucker），线条硬朗、克制。</summary>
    Architect = 0,

    /// <summary>艺术家：对采样点做移动平均平滑，去掉手抖但保留整体弧线。</summary>
    Artist = 1,

    /// <summary>漫画家：在采样点基础上加确定性的小幅抖动，制造手绘的毛边感。</summary>
    Cartoonist = 2,
}

/// <summary>
/// 手绘笔触的纯逻辑（v0.5.0 阶段一）：把原始采样点按风格重采样成**最终绘制点**。
///
/// **不引 WPF**：入参出参都是 <see cref="Vec2"/>，可脱离 UI 单测。
/// 编辑器 UI 层拿到点列表后只负责连成折线/路径绘制。
///
/// 三种风格是三种不同的「重采样」而不是三种"滤镜"：
/// - <see cref="StrokeRenderingStyle.Architect"/>：**点数变少**（直线化）；
/// - <see cref="StrokeRenderingStyle.Artist"/>：**点数不变**（只挪位置）；
/// - <see cref="StrokeRenderingStyle.Cartoonist"/>：**点数不变**（加抖动）。
///
/// 这个点数契约是刻意的：调用方（每帧重绘的实时预览）依赖"点数不会莫名膨胀"
/// 来保证描边性能，而"变少"正是 Architect 的可见效果本身。
///
/// ⚠ **确定性是硬契约**：三种风格都必须对同一输入给出逐位相同的输出。
/// 笔迹在拖动过程中每一帧都会重绘，一旦输出带随机性，用户看到的是笔画在抽搐，
/// 而不是手绘。所以 Cartoonist 的抖动用**由点序号推导的整数哈希**，不用 <c>Random</c>。
/// </summary>
public static class BrushStroke
{
    /// <summary>Architect 的简化容差相对笔宽的比例（粗笔容差大，简化得更狠）。</summary>
    private const double ArchitectToleranceRatio = 0.15;

    /// <summary>Cartoonist 的抖动幅度相对笔宽的比例。</summary>
    private const double CartoonistJitterRatio = 0.2;

    /// <summary>
    /// 平滑核：<c>[1, 2, 1] / 4</c>（窗口 3）。用二项式核而不是简单平均
    /// <c>[1,1,1]/3</c>，是因为后者对高频抖动的衰减更弱，且会把点整体推得更远
    /// （最大偏移约为 <c>[1,2,1]</c> 核的 1.33 倍），形状保持差一些。
    /// </summary>
    private const double SmoothCentreWeight = 0.5;
    private const double SmoothSideWeight = 0.25;

    /// <summary>抖动坐标取整用的哈希盐（换一个值就是另一套"手绘"，与算法无关）。</summary>
    private const uint JitterSaltX = 0x51ED270Bu;
    private const uint JitterSaltY = 0x9E3779B1u;

    /// <summary>
    /// 把原始采样点按该风格重采样成最终绘制点。
    ///
    /// 返回**新列表**，不修改入参（UI 层可能同时拿原始轨迹做别的绘制）。
    /// <paramref name="strokeWidth"/> 非法（0 / 负数 / NaN / 无穷）时按 1.0 兜底，
    /// 保证容差与抖动幅度始终是有限正数。
    /// </summary>
    /// <param name="points">原始采样点（图像像素坐标）。</param>
    /// <param name="style">手绘风格。</param>
    /// <param name="strokeWidth">笔宽（像素），决定 Architect 的容差与 Cartoonist 的抖动幅度。</param>
    public static IReadOnlyList<Vec2> Render(
        IReadOnlyList<Vec2> points, StrokeRenderingStyle style, double strokeWidth)
    {
        // 0 个点 / 1 个点没有"形状"可谈，三种风格都原样返回（不崩、也不偷偷造点）。
        if (points is null || points.Count == 0) return new List<Vec2>();
        if (points.Count == 1) return new List<Vec2> { points[0] };

        // 两个点：没有中间采样点，简化/平滑/抖动都无从下手，原样返回。
        if (points.Count == 2) return new List<Vec2> { points[0], points[1] };

        var width = NormalizeStrokeWidth(strokeWidth);

        return style switch
        {
            StrokeRenderingStyle.Architect => Simplify(
                points, width * ArchitectToleranceRatio),
            StrokeRenderingStyle.Artist => Smooth(points),
            StrokeRenderingStyle.Cartoonist => Jitter(
                points, width * CartoonistJitterRatio),
            // 未知风格（未来的枚举值）：不猜语义，原样返回比画错好。
            _ => new List<Vec2>(points),
        };
    }

    /// <summary>
    /// Architect：Douglas-Peucker 直线化。
    ///
    /// 递归地把「离首尾连线最远的点」保留下来，直到所有点的偏离都小于容差。
    /// **首尾点无条件保留**：它们是真正落笔/抬笔的位置，丢了笔画就会缩水。
    ///
    /// 用显式栈而不是递归：采样点上千个时递归深度可达点数级别，虽然实际上
    /// DP 的深度是 O(log n) 量级，显式栈也没坏处，且不必担心未来的深栈。
    /// </summary>
    private static List<Vec2> Simplify(IReadOnlyList<Vec2> points, double tolerance)
    {
        var count = points.Count;
        var keep = new bool[count];
        keep[0] = true;
        keep[count - 1] = true;

        var stack = new Stack<(int First, int Last)>();
        stack.Push((0, count - 1));

        while (stack.Count > 0)
        {
            var (first, last) = stack.Pop();

            // 相邻（中间没有待判定点）：这一段已经定案。
            if (last <= first + 1) continue;

            var maxDistance = -1.0;
            var farthest = -1;
            for (var i = first + 1; i < last; i++)
            {
                var d = PerpendicularDistance(points[i], points[first], points[last]);
                if (d > maxDistance)
                {
                    maxDistance = d;
                    farthest = i;
                }
            }

            // 整段都在容差内：只留两端。容差外则保留最远点，两侧继续递归。
            if (farthest > 0 && maxDistance > tolerance)
            {
                keep[farthest] = true;
                stack.Push((first, farthest));
                stack.Push((farthest, last));
            }
        }

        var result = new List<Vec2>(count);
        for (var i = 0; i < count; i++)
        {
            if (keep[i]) result.Add(points[i]);
        }
        return result;
    }

    /// <summary>
    /// Artist：<c>[1, 2, 1] / 4</c> 移动平均平滑（窗口 3）。
    ///
    /// 只动中间点，**首尾点固定**——起点和终点是用户实际落笔/抬笔的位置，
    /// 平滑把它们拉走会让笔画比画出来的短一截。
    ///
    /// 只做**一遍**：多遍会把低频的大弧线也压平（画个圆弧得到一条直线），
    /// 而这里的目标只是去掉手抖（高频），不是把笔画变成"顺滑的塑料感"。
    /// </summary>
    private static List<Vec2> Smooth(IReadOnlyList<Vec2> points)
    {
        var count = points.Count;
        var result = new List<Vec2>(count) { points[0] };

        for (var i = 1; i < count - 1; i++)
        {
            var prev = points[i - 1];
            var curr = points[i];
            var next = points[i + 1];

            result.Add(new Vec2(
                prev.X * SmoothSideWeight + curr.X * SmoothCentreWeight
                    + next.X * SmoothSideWeight,
                prev.Y * SmoothSideWeight + curr.Y * SmoothCentreWeight
                    + next.Y * SmoothSideWeight));
        }

        result.Add(points[count - 1]);
        return result;
    }

    /// <summary>
    /// Cartoonist：确定性抖动。
    ///
    /// 抖动量由**点序号**经整数哈希算出，所以同一输入永远得到同一输出
    /// （用 <c>Random</c> 会让每一帧的笔迹都不一样，等于画面在抽搐）。
    ///
    /// 首尾点固定：抖动的目的是让线条"毛"起来，而不是把笔画的起止位置往外推。
    /// 中间点的两轴偏移各取 <c>±幅度</c>，合成后长度不超过 <c>幅度 × √2</c>。
    /// </summary>
    private static List<Vec2> Jitter(IReadOnlyList<Vec2> points, double amplitude)
    {
        var count = points.Count;
        var result = new List<Vec2>(count);

        for (var i = 0; i < count; i++)
        {
            // 首尾不抖（见方法注释）。
            if (i == 0 || i == count - 1)
            {
                result.Add(points[i]);
                continue;
            }

            // 两个哈希各自映射到 [-1, 1) 得到两轴偏移。
            var dx = (DeterministicNoise(i, JitterSaltX) * 2.0 - 1.0) * amplitude;
            var dy = (DeterministicNoise(i, JitterSaltY) * 2.0 - 1.0) * amplitude;

            result.Add(new Vec2(points[i].X + dx, points[i].Y + dy));
        }

        return result;
    }

    /// <summary>
    /// 点 <paramref name="point"/> 到线段 <paramref name="a"/>–<paramref name="b"/> 的垂直距离。
    ///
    /// 线段退化成一点时（首尾重合）退回点到点距离：此时"垂线"没有定义，
    /// 用点到点距离才不会把整段判成 0 距离而误删中间点。
    /// </summary>
    private static double PerpendicularDistance(Vec2 point, Vec2 a, Vec2 b)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var lengthSquared = dx * dx + dy * dy;

        if (lengthSquared < 1e-18)
        {
            var px = point.X - a.X;
            var py = point.Y - a.Y;
            return Math.Sqrt(px * px + py * py);
        }

        // 叉积 / 底边长 = 高（垂距）。线段方向不限，取绝对值。
        var cross = (point.X - a.X) * dy - (point.Y - a.Y) * dx;
        return Math.Abs(cross) / Math.Sqrt(lengthSquared);
    }

    /// <summary>
    /// 笔宽兜底：0 / 负数 / NaN / 无穷一律当 1.0。
    ///
    /// 用 <c>!(width &gt; 0)</c> 而不是 <c>width &lt;= 0</c>：NaN 参与比较恒为 false，
    /// 只有取反才拦得住（同一个坑在 <see cref="Measurement.Distance"/> 里也踩过）。
    /// </summary>
    private static double NormalizeStrokeWidth(double strokeWidth) =>
        double.IsFinite(strokeWidth) && strokeWidth > 0 ? strokeWidth : 1.0;

    /// <summary>
    /// 由点序号推导的确定性噪声，返回 <c>[0, 1)</c>。
    ///
    /// 用的是标准的 32 位整数混合（xor-shift + 乘法），不是 <c>Random</c>：
    /// 它无状态、无种子、跨平台一致，同一个 index 永远给同一个值。
    /// </summary>
    private static double DeterministicNoise(int index, uint salt)
    {
        var hash = (uint)index * 0x9E3779B1u + salt;
        hash ^= hash >> 16;
        hash *= 0x7FEB352Du;
        hash ^= hash >> 15;
        hash *= 0x846CA68Bu;
        hash ^= hash >> 16;

        // 除以 2^32 得到 [0, 1)；用 4294967296.0（不是 4294967295）保证上界严格小于 1。
        return hash / 4294967296.0;
    }
}

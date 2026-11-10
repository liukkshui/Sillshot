namespace Hangline.Core;

/// <summary>
/// 箭头「形态」（v0.5.0 阶段一，照 Snow Shot 的 <c>arrowType</c>）。
///
/// 三种形态决定**箭杆**怎么走，与头型（<see cref="ArrowheadKind"/>）互不影响：
/// <list type="bullet">
///   <item><see cref="Straight"/>：直线杆（既有外观）。</item>
///   <item><see cref="Curve"/>：二次贝塞尔曲线杆。</item>
///   <item><see cref="Elbow"/>：折线杆（先沿主方向走，再折向终点）。</item>
/// </list>
/// </summary>
public enum ArrowType
{
    /// <summary>直线：两点之间一条线段。</summary>
    Straight,

    /// <summary>曲线：二次贝塞尔，控制点在中垂线方向偏出弦长的 20%。</summary>
    Curve,

    /// <summary>折线：在 80% 处转折，先沿主方向（|ΔX| ≥ |ΔY| 时沿 X）再沿另一轴。</summary>
    Elbow,
}

/// <summary>
/// 箭杆「粗细样式」（v0.5.0 阶段一，照 Snow Shot 的 <c>arrowShaftType</c> / <c>arrowRatio</c>）。
/// </summary>
public enum ArrowShaftType
{
    /// <summary>等宽：从起点到终点宽度处处等于 <c>strokeWidth</c>。</summary>
    Plain,

    /// <summary>渐细：起点宽 <c>strokeWidth</c>，终点宽 <c>strokeWidth × taperRatio</c>。</summary>
    Tapered,
}

/// <summary>
/// 箭头杆的采样点计算（v0.5.0 阶段一）：不依赖 WPF，可脱离 UI 单测。
///
/// 输出的是**中心线**采样点，不是带宽的多边形——带宽那条路走
/// <see cref="ArrowShaft.Outline"/>。拆成两步是有意的：
/// 形态决定「线怎么走」，粗细决定「线多宽」，两者正交。
/// </summary>
public static class ArrowPath
{
    /// <summary>曲线的默认采样点数（含首尾两个端点）。</summary>
    public const int DefaultSamples = 24;

    /// <summary>曲线控制点相对弦长的偏移比例（20%）。</summary>
    private const double CurveBulgeRatio = 0.20;

    /// <summary>折线转折点位于全程的比例（80%）。</summary>
    private const double ElbowTurnRatio = 0.80;

    /// <summary>
    /// 生成箭头杆的中心线采样点（从 <paramref name="start"/> 到 <paramref name="end"/>）。
    /// </summary>
    /// <param name="start">起点（尾部）。</param>
    /// <param name="end">终点（头尖那一侧）。</param>
    /// <param name="type">杆的形态。</param>
    /// <param name="samples">
    /// 采样点数，**只影响 <see cref="ArrowType.Curve"/>**；小于 2 一律夹到 2。
    /// 另外两种形态的点数是固定的（直线 2 点、折线 3 点）。
    /// </param>
    /// <remarks>
    /// 任何形态都保证首点 = <paramref name="start"/>、末点 = <paramref name="end"/>，
    /// 否则头型会脱离杆的末端漂在图上。零长度输入退化成重复点，绝不产生 NaN。
    /// </remarks>
    public static IReadOnlyList<Vec2> Shaft(
        Vec2 start, Vec2 end, ArrowType type, int samples = DefaultSamples)
    {
        return type switch
        {
            ArrowType.Curve => Curve(start, end, samples),
            ArrowType.Elbow => Elbow(start, end),
            _ => new[] { start, end },      // Straight 以及任何未知值都当直线
        };
    }

    /// <summary>
    /// 二次贝塞尔采样：控制点在**两端中垂线**方向偏出弦长的 20%。
    ///
    /// 偏移取弦的左法向 <c>(-dy, dx)</c>，于是「从左到右」的箭头向下弯、
    /// 竖直向下的箭头向左弯——同一套符号约定，换方向也自然。
    /// </summary>
    private static IReadOnlyList<Vec2> Curve(Vec2 start, Vec2 end, int samples)
    {
        var n = Math.Max(2, samples);

        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var chord = Math.Sqrt(dx * dx + dy * dy);

        // 零长度弦：方向和法向都没有定义，直接退化成重复点（调用方画不出东西）。
        if (chord < 1e-9 || !double.IsFinite(chord))
        {
            return Repeat(start, n);
        }

        // 单位法向（左法向）。
        var nx = -dy / chord;
        var ny = dx / chord;

        // 控制点 = 弦中点 + 法向 × 弦长 × 20%。
        var cx = (start.X + end.X) / 2 + nx * chord * CurveBulgeRatio;
        var cy = (start.Y + end.Y) / 2 + ny * chord * CurveBulgeRatio;

        var pts = new List<Vec2>(n);
        for (var i = 0; i < n; i++)
        {
            var t = (double)i / (n - 1);
            var it = 1 - t;

            // 二次贝塞尔：B(t) = (1-t)²·P0 + 2(1-t)t·C + t²·P2。
            pts.Add(new Vec2(
                it * it * start.X + 2 * it * t * cx + t * t * end.X,
                it * it * start.Y + 2 * it * t * cy + t * t * end.Y));
        }

        // 数值误差可能让首尾点差个 1e-16；显式钉回去，保证与端点逐字相等。
        pts[0] = start;
        pts[n - 1] = end;
        return pts;
    }

    /// <summary>
    /// 折线：在 80% 处转折。主方向按**位移绝对值**判断——
    /// |ΔX| ≥ |ΔY| 时先沿 X 走到 80% 再竖着插到终点（键盘折线箭头），否则反之。
    /// </summary>
    private static IReadOnlyList<Vec2> Elbow(Vec2 start, Vec2 end)
    {
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;

        var turn = Math.Abs(dx) >= Math.Abs(dy)
            ? new Vec2(start.X + dx * ElbowTurnRatio, start.Y)
            : new Vec2(start.X, start.Y + dy * ElbowTurnRatio);

        return new[] { start, turn, end };
    }

    /// <summary>把同一个点重复 <paramref name="count"/> 次（退化情形的安全出口）。</summary>
    private static IReadOnlyList<Vec2> Repeat(Vec2 p, int count)
    {
        var pts = new Vec2[count];
        for (var i = 0; i < count; i++) pts[i] = p;
        return pts;
    }
}

/// <summary>
/// 箭杆带宽多边形的计算（v0.5.0 阶段一）：不依赖 WPF，可脱离 UI 单测。
///
/// 输入是中心线采样点（<see cref="ArrowPath.Shaft"/> 的输出），输出是**闭合轮廓**：
/// 先沿一侧正向走完，再沿另一侧反向走回来。渲染层把它当多边形填充即可。
/// </summary>
public static class ArrowShaft
{
    /// <summary><c>taperRatio</c> 的合法下限：再细就看不见了。</summary>
    public const double MinTaperRatio = 0.05;

    /// <summary><c>taperRatio</c> 的合法上限：1.0 等于等宽（退化成 Plain）。</summary>
    public const double MaxTaperRatio = 1.0;

    /// <summary>
    /// 算箭杆的多边形轮廓（渐细时是楔形，否则是等宽带条）。
    /// </summary>
    /// <param name="shaftPoints">中心线采样点，至少 2 个。</param>
    /// <param name="strokeWidth">线宽（起点宽）。</param>
    /// <param name="type">粗细样式。</param>
    /// <param name="taperRatio">
    /// 终点宽相对起点宽的比例，**先用后夹**到 [0.05, 1.0]。
    /// 只有 <see cref="ArrowShaftType.Tapered"/> 会用到它。
    /// </param>
    /// <returns>
    /// 闭合轮廓：<c>2 × n</c> 个点。点数不足 2、线宽不为正数时返回空列表
    /// （调用方据此不画，而不是画出一个畸形）。
    /// </returns>
    public static IReadOnlyList<Vec2> Outline(
        IReadOnlyList<Vec2> shaftPoints, double strokeWidth,
        ArrowShaftType type, double taperRatio = 0.35)
    {
        if (shaftPoints is null || shaftPoints.Count < 2) return Array.Empty<Vec2>();
        if (!(strokeWidth > 0) || !double.IsFinite(strokeWidth)) return Array.Empty<Vec2>();

        var n = shaftPoints.Count;
        var normals = ComputeNormals(shaftPoints);

        var ratio = Math.Clamp(taperRatio, MinTaperRatio, MaxTaperRatio);

        var left = new Vec2[n];
        var right = new Vec2[n];

        for (var i = 0; i < n; i++)
        {
            // 半宽按索引线性插值：Plain 的两端相等，所以处处等宽。
            var t = n == 1 ? 0.0 : (double)i / (n - 1);
            var width = type == ArrowShaftType.Tapered
                ? strokeWidth * (1 + (ratio - 1) * t)
                : strokeWidth;
            var half = width / 2;

            var p = shaftPoints[i];
            var nv = normals[i];

            left[i] = new Vec2(p.X + nv.X * half, p.Y + nv.Y * half);
            right[i] = new Vec2(p.X - nv.X * half, p.Y - nv.Y * half);
        }

        // 轮廓 = 左岸正序 + 右岸逆序（这样才能首尾相接成闭合环）。
        var outline = new List<Vec2>(n * 2);
        for (var i = 0; i < n; i++) outline.Add(left[i]);
        for (var i = n - 1; i >= 0; i--) outline.Add(right[i]);
        return outline;
    }

    /// <summary>
    /// 逐点的单位法向（弦的左法向 <c>(-ty, tx)</c>）。
    ///
    /// 折线拐点用「前后邻点的差」求切向（中心差分），比只用单侧更平顺。
    /// 重复点会让切向退化成零向量：此时先借用**已算出的**法向，
    /// 一个都没有就向后借，最后兜底 <c>(0, 1)</c>——绝不做除零。
    /// </summary>
    private static Vec2[] ComputeNormals(IReadOnlyList<Vec2> pts)
    {
        var n = pts.Count;
        var normals = new Vec2[n];
        var valid = new bool[n];

        for (var i = 0; i < n; i++)
        {
            var a = i == 0 ? pts[0] : pts[i - 1];
            var b = i == n - 1 ? pts[n - 1] : pts[i + 1];

            var tx = b.X - a.X;
            var ty = b.Y - a.Y;
            var len = Math.Sqrt(tx * tx + ty * ty);

            if (len < 1e-9 || !double.IsFinite(len)) continue;

            normals[i] = new Vec2(-ty / len, tx / len);
            valid[i] = true;
        }

        // 退化点：优先向前借（保持上一段的朝向），否则向后借。
        for (var i = 0; i < n; i++)
        {
            if (valid[i]) continue;

            for (var j = i - 1; j >= 0; j--)
            {
                if (!valid[j]) continue;
                normals[i] = normals[j];
                valid[i] = true;
                break;
            }

            if (valid[i]) continue;

            for (var j = i + 1; j < n; j++)
            {
                if (!valid[j]) continue;
                normals[i] = normals[j];
                valid[i] = true;
                break;
            }

            if (!valid[i]) normals[i] = new Vec2(0, 1);   // 全部退化：兜底法向
        }

        return normals;
    }
}

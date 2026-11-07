namespace Hangline.Core.ScrollCapture;

/// <summary>
/// 运动估计的结局（对应 Snow Shot 的 <c>MotionOutcome</c>）。
///
/// **这三个值的区分是本次优化的核心**：既有代码把「匹配不上」等同于「没有运动」，
/// 自动滚动据此判「到底」提前收工。<see cref="Indeterminate"/> 正是为了把
/// 「说不准」从「确实没动」里分离出来。
/// </summary>
public enum MotionOutcome
{
    /// <summary>找到了可信位移。</summary>
    Motion,

    /// <summary>内容确实没动（同一帧）。</summary>
    NoMotion,

    /// <summary>说不准——<b>不要</b>把它当成「到底」。这是本次优化的关键区分。</summary>
    Indeterminate,
}

/// <summary>一个 dy 候选的打分明细（对应 Snow Shot 的 <c>CandidateDiagnostics</c>）。</summary>
public readonly record struct MotionCandidate(
    int Dy,
    int InlierTiles,
    double SupportShare,
    double SpatialCoverage,
    double AlignmentError,
    double Score);

/// <summary>一次运动估计的完整结果，含可诊断的候选明细。</summary>
public readonly record struct MotionEstimate(
    MotionOutcome Outcome,
    int Dy,
    double Confidence,
    int ReferenceTiles,
    int MatchedTiles,
    IReadOnlyList<MotionCandidate> Candidates);

/// <summary>
/// 块级运动估计器的参数。默认值照 Snow Shot 的 <c>MotionEstimatorOptions</c>。
/// </summary>
public sealed class TileMotionOptions
{
    /// <summary>块边长（像素）。参考 Snow Shot 的 32。</summary>
    public int TileSize = 32;

    /// <summary>最小可信置信度。</summary>
    public double MinConfidence = 0.65;

    /// <summary>位移不能超过帧高的这个比例（更大的位移不是「滚动」，是换页）。</summary>
    public double MaxMotionRatio = 0.60;

    /// <summary>单侧最多保留多少个候选。</summary>
    public int MaxCandidates = 8;
}

/// <summary>
/// 块级（Tile）运动估计器（v0.4.1 / Task S Phase B）——主匹配通道的**二路兜底**。
///
/// 为什么需要它：<see cref="Stitcher.FindOverlap"/> 只有「行」这一个方向的信息，
/// 行哈希把横向结构压平了。低纹理页面（大片空白、细线条表格）行与行之间几乎无差别，
/// 候选撞成一堆、<c>MinInlierShare</c> 全过不了，于是报 <c>NoOverlap</c>。
///
/// 这里换成**二维块网格**：每块算一个「块内 4×4 子块均值哈希」，
/// 相当于一个很小的描述子，对 ±几级重绘噪声不敏感。
/// **刻意不用 ORB**：orb.rs 81KB、含 FAST 角点 + BRIEF + 金字塔，
/// 移植到 C# 是几千行且要调参。我们要的是它**打分与决策的骨架**，不是它的算子。
/// </summary>
public static class TileMotionEstimator
{
    /// <summary>块内子块划分的边长：4×4 = 16 个子块，构成一个很小的「描述子」。</summary>
    private const int SubTilesPerAxis = 4;

    /// <summary>块哈希里每个子块均值按这个量化粒度归并，抵消 ±几级重绘噪声。</summary>
    private const int ToneQuantum = 8;

    /// <summary>纵向空间覆盖度分几带统计（对应 Snow Shot 的 spatial_coverage）。</summary>
    private const int CoverageBands = 4;

    /// <summary>置信度低于这个值时算「说不准」（而不是「没动」）。</summary>
    private const double IndeterminateFloor = 0.30;

    /// <summary>打分权重：刻意写死在这里，是刻意的简化。</summary>
    private const double SupportWeight = 0.50;
    private const double CoverageWeight = 0.35;
    private const double ErrorWeight = 0.15;

    /// <summary>判断「两帧块哈希序列完全相同」时容忍的差异块数（重绘噪声）。</summary>
    private const int IdenticalTolerance = 0;

    /// <summary>
    /// 每个参考块平均允许多少个「同哈希」匹配才还认为块描述子有区分度。
    /// 超过这个值说明哈希撞得太多（低纹理页面），此时挑最高分等于随机选位移。
    /// </summary>
    private const double AmbiguityLimit = 2.0;

    /// <summary>
    /// 估计 <paramref name="prev"/> → <paramref name="cur"/> 的竖直位移。
    /// <paramref name="ignoreRightPixels"/> 排除滚动条，<paramref name="ignoreTopRows"/> 排除固定标题栏。
    /// </summary>
    public static MotionEstimate Estimate(
        ReadOnlySpan<byte> prev, ReadOnlySpan<byte> cur, int width,
        int ignoreRightPixels, int ignoreTopRows, TileMotionOptions? options)
    {
        var opt = options ?? new TileMotionOptions();
        var indeterminate = new MotionEstimate(
            MotionOutcome.Indeterminate, 0, 0.0, 0, 0, Array.Empty<MotionCandidate>());

        if (width <= 0) return indeterminate;

        var stride = width * 4;
        if (stride <= 0) return indeterminate;

        var h = prev.Length / stride;
        if (h <= 0) return indeterminate;
        if (cur.Length / stride < h) h = cur.Length / stride;
        if (h <= 0) return indeterminate;

        var tile = opt.TileSize;
        if (tile <= 0) return indeterminate;

        var usableWidth = ignoreRightPixels > 0 && width > ignoreRightPixels
            ? width - ignoreRightPixels
            : width;
        if (usableWidth < 1) return indeterminate;

        var topRows = Math.Clamp(ignoreTopRows, 0, h);

        // ── 1. 切块：两帧各建一张块哈希网格 ──
        var grid = BuildTileGrid(prev, stride, width, usableWidth, h, topRows, tile, out var cols, out var rows);
        if (cols <= 0 || rows <= 0 || grid.Length == 0) return indeterminate;

        var curGrid = BuildTileGrid(cur, stride, width, usableWidth, h, topRows, tile, out var curCols, out var curRows);
        if (curCols != cols || curRows != rows) return indeterminate;

        var referenceTiles = grid.Length;

        // 参考块太少（极小的截图）→ 说不准，而不是「没动」。
        if (referenceTiles < 4 || grid.Length == curGrid.Length && curGrid.Length < 4)
        {
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, 0, Array.Empty<MotionCandidate>());
        }

        // ── 2. 匹配：统计所有「相同哈希」对的块行差，做直方图（桶宽 = TileSize）──
        // 整数网格决定了粗粒度只能是 TileSize 的倍数，精修交给 AlignmentRefiner。
        //
        // 注意这里必须按**参考块**去重：一个参考块可能同时撞上 cur 里的好几个块
        // （一对多）。若按「匹配对数」计数，SupportShare 会算出大于 1 的荒谬值，
        // 而且哈希碰撞越多、分数反而越高——低纹理页面会被这个偏差直接带沟里。
        // Snow Shot 的 inlier_tiles 也是块的**个数**，不是一个对数。
        var bucketInliers = new Dictionary<int, HashSet<int>>();
        var bucketBands = new Dictionary<int, HashSet<int>>();

        var matchedRefTiles = 0;
        var ambiguousPairs = 0;

        var curIndex = new Dictionary<ulong, List<int>>(curGrid.Length);
        for (var i = 0; i < curGrid.Length; i++)
        {
            var list = curIndex.TryGetValue(curGrid[i], out var existing) ? existing : new List<int>();
            if (list.Count == 0) curIndex[curGrid[i]] = list;
            list.Add(i);
        }

        for (var i = 0; i < grid.Length; i++)
        {
            var matches = curIndex.TryGetValue(grid[i], out var hits) ? hits : null;
            if (matches is null) continue;

            matchedRefTiles++;
            ambiguousPairs += matches.Count;

            var prevRow = i / cols;
            foreach (var j in matches)
            {
                var curRow = j / cols;
                var dy = (prevRow - curRow) * tile;
                if (dy == 0) continue;   // 同位置重合，对「位移」没有信息量

                var inliers = bucketInliers.TryGetValue(dy, out var s) ? s : new HashSet<int>();
                if (inliers.Count == 0) bucketInliers[dy] = inliers;
                inliers.Add(i);

                // 空间覆盖：按「块在参考帧里的纵向位置」归到 4 带，统计每带有多少匹配块。
                var band = Math.Min(CoverageBands - 1, prevRow * CoverageBands / Math.Max(1, rows));
                var bands = bucketBands.TryGetValue(dy, out var b) ? b : new HashSet<int>();
                if (bands.Count == 0) bucketBands[dy] = bands;
                bands.Add(band);
            }
        }

        // 哈希没有区分度：每个参考块平均撞上 2 个以上位置，说明块描述子太粗
        // （典型是低纹理页面：整块整块长得一样）。此时任何 dy 都能「匹配得很好」，
        // 硬挑最高分等于随机选一个位移 —— 必须明说「说不准」。
        if (matchedRefTiles >= 4 && ambiguousPairs > matchedRefTiles * AmbiguityLimit)
        {
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, matchedRefTiles,
                Array.Empty<MotionCandidate>());
        }

        // ── 3. 候选筛选与打分 ──
        var maxShift = h * opt.MaxMotionRatio;
        var candidates = new List<MotionCandidate>();

        foreach (var pair in bucketInliers)
        {
            var dy = pair.Key;
            var inliers = pair.Value.Count;

            // 位移大到不像「滚动」而像「换页」→ 直接丢弃。
            if (Math.Abs(dy) > maxShift) continue;

            var supportShare = inliers / (double)referenceTiles;
            var bands = bucketBands.TryGetValue(dy, out var b) ? b.Count : 0;
            var spatialCoverage = Math.Min(1.0, bands / (double)CoverageBands);

            // 用精确到整数行的抽样 SAD 复核这个块级候选（searchRows = 0 表示不许挪）。
            var aligned = AlignmentRefiner.Refine(prev, cur, width, ignoreRightPixels, dy, 0);
            var alignmentError = aligned.Error;

            var errorScore = alignmentError >= 64.0 ? 0.0 : 1.0 - alignmentError / 64.0;
            var score = supportShare * SupportWeight
                      + spatialCoverage * CoverageWeight
                      + errorScore * ErrorWeight;

            candidates.Add(new MotionCandidate(
                dy, inliers, supportShare, spatialCoverage, alignmentError, score));
        }

        candidates.Sort((a, b) =>
        {
            var c = b.Score.CompareTo(a.Score);
            if (c != 0) return c;
            c = b.InlierTiles.CompareTo(a.InlierTiles);
            if (c != 0) return c;
            return Math.Abs(a.Dy).CompareTo(Math.Abs(b.Dy));
        });

        if (candidates.Count > opt.MaxCandidates)
        {
            candidates.RemoveRange(opt.MaxCandidates, candidates.Count - opt.MaxCandidates);
        }

        var matchedTiles = candidates.Count > 0 ? candidates[0].InlierTiles : 0;

        // ── 4. 结论 ──
        // 先判「完全相同」：只有块哈希序列逐块相等才算 NoMotion。
        // 注意顺序——必须在「没有候选」的 Indeterminate 之前判，但也不能反过来
        // 把「匹配不上」说成 NoMotion（那就是本次要修的病根）。
        if (AreTileGridsIdentical(grid, curGrid))
        {
            return new MotionEstimate(
                MotionOutcome.NoMotion, 0, 1.0, referenceTiles, referenceTiles, candidates);
        }

        if (candidates.Count == 0)
        {
            // 一个候选都没有：可能是全无共同块（换页），也可能是位移超限被丢光。
            // 一律「说不准」，绝不硬给位移。
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, 0, candidates);
        }

        var best = candidates[0];

        if (best.Score >= opt.MinConfidence)
        {
            return new MotionEstimate(
                MotionOutcome.Motion, best.Dy, best.Score, referenceTiles, best.InlierTiles, candidates);
        }

        if (best.Score >= IndeterminateFloor)
        {
            // **最重要的分支**：有候选但不够可信。
            // 以前这里会被当成 NoOverlap，自动滚动进而当成「到底」，导致过早收工。
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, best.Score, referenceTiles, best.InlierTiles, candidates);
        }

        return new MotionEstimate(
            MotionOutcome.Indeterminate, 0, best.Score, referenceTiles, best.InlierTiles, candidates);
    }

    /// <summary>把一帧切成块网格，每块算一个「块内 4×4 子块均值」混合而成的哈希。</summary>
    private static ulong[] BuildTileGrid(
        ReadOnlySpan<byte> bgra, int stride, int width, int usableWidth,
        int height, int topRows, int tile, out int cols, out int rows)
    {
        cols = usableWidth / tile;
        rows = (height - topRows) / tile;
        if (cols <= 0 || rows <= 0) return Array.Empty<ulong>();

        var result = new ulong[cols * rows];

        for (var tr = 0; tr < rows; tr++)
        {
            var y0 = topRows + tr * tile;
            for (var tc = 0; tc < cols; tc++)
            {
                var x0 = tc * tile;
                result[tr * cols + tc] = TileHash(bgra, stride, x0, y0, tile);
            }
        }

        return result;
    }

    /// <summary>
    /// 块哈希：块内 4×4 子块，每个子块求 RGB 均值（按 <see cref="ToneQuantum"/> 归并），
    /// 再把 16 个子块的分量混成一个 ulong。
    ///
    /// 与 <see cref="RowHash"/> 的区别是它是**二维**的：横向结构也进哈希，
    /// 所以低纹理的整行纯色不会像在行哈希里那样把信息全部抹平。
    /// （刻意不改 <see cref="RowHash"/>，那个是主通道的契约。）
    /// </summary>
    private static ulong TileHash(ReadOnlySpan<byte> bgra, int stride, int x0, int y0, int tile)
    {
        var sub = Math.Max(1, tile / SubTilesPerAxis);
        var h = 0UL;

        for (var sy = 0; sy < SubTilesPerAxis; sy++)
        {
            var yStart = y0 + sy * sub;
            var yEnd = Math.Min(yStart + sub, y0 + tile);

            for (var sx = 0; sx < SubTilesPerAxis; sx++)
            {
                var xStart = x0 + sx * sub;
                var xEnd = Math.Min(xStart + sub, x0 + tile);

                long bSum = 0, gSum = 0, rSum = 0;
                long count = 0;

                for (var y = yStart; y < yEnd; y++)
                {
                    var rowStart = y * stride;
                    for (var x = xStart; x < xEnd; x++)
                    {
                        var i = rowStart + x * 4;
                        bSum += bgra[i];
                        gSum += bgra[i + 1];
                        rSum += bgra[i + 2];
                        count++;
                    }
                }

                if (count == 0) continue;

                var r = (ulong)((rSum / count / ToneQuantum) * ToneQuantum);
                var g = (ulong)((gSum / count / ToneQuantum) * ToneQuantum);
                var b = (ulong)((bSum / count / ToneQuantum) * ToneQuantum);

                // 子块的位置（sy,sx）也要参与，否则「明暗互换」的两块会撞哈希。
                var subHash = r * 73856093UL + g * 19349663UL + b * 83492791UL;
                var shift = (sy * SubTilesPerAxis + sx) % 61;
                h ^= (subHash << shift) | (subHash >> (64 - shift));
                h *= 0x517c_c1b7_2722_0a95UL;
            }
        }

        return h;
    }

    /// <summary>两帧块哈希网格是否逐块相同（容忍 <see cref="IdenticalTolerance"/> 个差异块）。</summary>
    private static bool AreTileGridsIdentical(ulong[] a, ulong[] b)
    {
        if (a.Length != b.Length) return false;

        var diff = 0;
        for (var i = 0; i < a.Length; i++)
        {
            if (a[i] != b[i] && ++diff > IdenticalTolerance) return false;
        }

        return true;
    }
}

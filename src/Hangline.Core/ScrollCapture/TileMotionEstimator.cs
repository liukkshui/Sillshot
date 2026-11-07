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

    /// <summary>
    /// 单个 4×4 子块的均值差在多少以内算「这一块对上了」（0~255 的灰度级）。
    /// 真实界面的重绘与抗锯齿差异通常是个位数到十几级，取 16 留出余量。
    /// </summary>
    public double InlierTolerance = 16.0;

    /// <summary>
    /// 冠军候选的**平均子块均值差**必须低于这个值，才算「真的对上了」。
    /// 只看「在这对帧里相对最小」是不够的：滑动 SAD 对任意两帧都能滑到一个
    /// 相对更小的位置；必须让绝对误差落到噪声量级，否则就是硬拼错误内容。
    ///
    /// 实测标定（200×400 合成帧）：真实对齐 err≈0.0；完全无关的随机内容 err≈7.1。
    /// 取 4.0 能把两者干净分开，同时给真实界面重绘留出余量。
    /// </summary>
    public double MaxAlignmentError = 4.0;

    /// <summary>
    /// 参考帧的**纵向细节量**下限（相邻块行的平均绝对差，灰度级）。
    /// 低于它说明纵向几乎没有纹理（纯色、大片空白），任何 dy 的误差都差不多，
    /// 必须报「说不准」而不是挑一个最高分。
    /// </summary>
    public double MinVerticalDetail = 2.0;

    /// <summary>
    /// **周期歧义**的误差容差：一个与冠军**位移明显不同**（≥ <see cref="PeriodicMinDistance"/> 行）
    /// 的候选，若它的误差**也几乎为零**（≤ 本值），说明「多个位移都说得通」
    /// → 必须报 <see cref="MotionOutcome.Indeterminate"/>。
    ///
    /// 为什么需要它：等高列表、表格、图标墙、重复代码块这类**周期行内容**，
    /// 真实 dy 与 dy±period 的误差**全是 0**（实测 period=45 时
    /// dy=15/-30/60/-75/105/-120 误差一律 0.0000、分数并列 1.00000）。
    /// 此时挑「误差最小」等于随机选一个、拼上去就凭空多出上百行错误内容。
    ///
    /// 为什么阈值要这么小（0.02）：正常内容的最佳候选之后误差立刻拉开
    /// （实测非周期 dy=64 时次佳是 1.8328），而周期内容的并列候选误差是**精确 0**。
    /// 用「误差差 < 0.02」会把正常帧的 ±1 行抖动误判成歧义（实测踩过这个坑）。
    /// </summary>
    public double MaxPeriodicAmbiguity = 0.02;

    /// <summary>
    /// 判定「两个候选是不同位移」的最小行距。小于它的两个 dy 视为同一个位移的抖动，
    /// 不算周期歧义（否则正常对齐的 ±1 行会一直被误伤）。
    /// </summary>
    public int PeriodicMinDistance = 8;
}

/// <summary>
/// 块级（Tile）运动估计器（v0.4.1 / Task S Phase B）——主匹配通道的**二路兜底**。
///
/// 为什么需要它：<see cref="Stitcher.FindOverlap"/> 只有「行」这一个方向的信息，
/// 行哈希把横向结构压平了。低纹理页面（大片空白、细线条表格）行与行之间几乎无差别，
/// 候选撞成一堆、<c>MinInlierShare</c> 全过不了，于是报 <c>NoOverlap</c>。
///
/// 这里换成**二维块网格**，并照搬 Snow Shot 的打分骨架
/// （inlier_tiles / weighted_support / spatial_coverage / alignment_error / score）。
/// **刻意不用 ORB**：orb.rs 81KB、含 FAST 角点 + BRIEF + 金字塔，
/// 移植到 C# 是几千行且要调参。我们要的是它**打分与决策的骨架**，不是它的算子。
///
/// ── 一处刻意的偏离（实测依据见 task-S-report.md）──
/// 简报原本写的是「块哈希精确相等 + 行差直方图」。探针实测发现这条路有个死结：
/// 块网格行起点只能是 <see cref="TileMotionOptions.TileSize"/> 的整数倍，
/// 于是精确哈希相等**只能**匹配「dy 恰为 TileSize 整数倍」的情况。
/// 真实滚动的 dy 由滚轮标定决定，几乎从不落在 32 的倍数上
/// （实测 dy=-100 时匹配块数 = 0，兜底等于完全不生效）。
/// 因此匹配层改为「**块描述子的滑动 SAD**」：仍然切 tile、仍然用那三项打分，
/// 但块窗口可以在**任意行起点**滑动，于是任意整数 dy 都有可评估误差。
///
/// 块描述子 = 块内 4×4 个子块各自的均值（共 16 个分量），
/// 这是「块哈希」思路的连续化版本：保留块内的**纵向与横向结构**，
/// 只用均值差比较，因此对 ±几级重绘噪声不敏感、又能按 1 行步长滑动。
/// （**不能**把它退化成「整块单个均值」——那样纵向结构被抹平，
/// 无关内容的块均值差会低到 1~2 级，会直接把噪声判成 Motion。实测踩过这个坑。）
/// </summary>
public static class TileMotionEstimator
{
    /// <summary>块内子块划分的边长：4×4 = 16 个子块，构成一个很小的「描述子」。</summary>
    private const int SubTilesPerAxis = 4;

    /// <summary>纵向空间覆盖度分几带统计（对应 Snow Shot 的 spatial_coverage）。</summary>
    private const int CoverageBands = 4;

    /// <summary>打分权重：刻意写死在这里，是刻意的简化。</summary>
    private const double SupportWeight = 0.50;
    private const double CoverageWeight = 0.35;
    private const double ErrorWeight = 0.15;

    /// <summary>误差量程：把平均子块均值差归一化到 0~1（超过就算最差）。</summary>
    private const double ErrorScale = 64.0;

    /// <summary>
    /// 冠军至少要领先亚军这么多分，才认为「这个位移是唯一的」。
    ///
    /// **实测标定（这是审阅轮的关键修正）**：
    /// - 正常非周期内容 dy=64：冠军 1.00000，亚军 0.99570 → margin ≈ **0.00430**；
    /// - 周期内容：多个候选**精确并列** 1.00000 → margin ≈ **0.000001**（浮点噪声）。
    ///
    /// 所以阈值必须落在两者之间，取 0.001（比浮点噪声大、又远小于正常帧的 0.0043）。
    /// 原来取的 0.10 会**饿死所有正常帧**（实测 6 条回归全挂）；
    /// 靠 `best.Score >= MinConfidence * 1.5` 豁免又会让周期内容溜过去（审阅者实测 margin=1e-6 仍判 Motion）。
    /// **没有中间地带，只能按真实分布定阈值。**
    /// </summary>
    private const double SeparationMargin = 0.001;

    /// <summary>
    /// 估计 <paramref name="prev"/> → <paramref name="cur"/> 的竖直位移。
    /// <paramref name="ignoreRightPixels"/> 排除滚动条，<paramref name="ignoreTopRows"/> 排除固定标题栏。
    /// </summary>
    public static MotionEstimate Estimate(
        ReadOnlySpan<byte> prev, ReadOnlySpan<byte> cur, int width,
        int ignoreRightPixels, int ignoreTopRows, TileMotionOptions? options)
    {
        var opt = options ?? new TileMotionOptions();
        var none = Array.Empty<MotionCandidate>();

        if (width <= 0) return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        var stride = width * 4;
        if (stride <= 0) return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        var h = Math.Min(prev.Length / stride, cur.Length / stride);
        if (h <= 0) return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        var tile = opt.TileSize;
        if (tile <= 0) return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        var sub = tile / SubTilesPerAxis;
        if (sub <= 0) return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        var usableWidth = ignoreRightPixels > 0 && width > ignoreRightPixels
            ? width - ignoreRightPixels
            : width;
        if (usableWidth < tile) return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        var topRows = Math.Clamp(ignoreTopRows, 0, h);
        if (h - topRows < tile)
            return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        // 横向按 tile 切成段；每段内再按 sub 切成 4 个子块列。
        var segCols = usableWidth / tile;
        var rows = (h - topRows) / tile;
        if (segCols <= 0 || rows <= 0)
            return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, 0, 0, none);

        var subCols = segCols * SubTilesPerAxis;
        var referenceTiles = rows * segCols;

        // 参考块太少（极小的截图）→ 说不准，而不是「没动」。
        if (referenceTiles < 4)
            return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, 0, none);

        // ── 1. 预计算：每行「横向子块列」的绿通道均值，再做纵向前缀和 ──
        // 之后「任意行起点、任意子块」的均值都是 O(1) 查询，
        // 于是 dy 可以按 1 行步长滑动，不受 tile 网格整数倍限制。
        var prevPrefix = BuildCellPrefix(prev, stride, subCols, usableWidth, h);
        var curPrefix = BuildCellPrefix(cur, stride, subCols, usableWidth, h);
        if (prevPrefix is null || curPrefix is null)
            return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, 0, none);

        // ── 2. 纵向细节量：太低就一律「说不准」──
        // 判据用**纵向块行之间的差异幅度**（而不是它的标准差）：
        // 如果相邻块行几乎一样（大片纯色/大片空白），任何 dy 的误差都差不多，
        // 挑最高分等于随机选位移，必须明说「说不准」。
        // （实测：用「差异的标准差」会误伤正常帧——真实内容的行高起伏本来就很均匀。）
        //
        // **必须先判，再判 NoMotion**（审阅轮修正）：
        // 低纹理页面（纯色/近纯色）滚动时，两帧的块描述子也可能几乎一致，
        // 于是「完全相同」会误报 NoMotion。而「说不准」和「没动」是**两件不同的事**，
        // 把前者说成后者正是本任务要修的病根。宁可说「说不准」，也不要断言「没动」。
        var detail = VerticalDetail(prevPrefix, subCols, segCols, sub, tile, topRows, rows);
        if (detail < opt.MinVerticalDetail)
        {
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, 0, none);
        }

        // ── 2b. 纵向有纹理，且两帧描述子逐块逐分量完全相同 → 才敢说 NoMotion ──
        if (DescriptorsMatch(prevPrefix, curPrefix, subCols, sub, tile, topRows, rows))
        {
            return new MotionEstimate(
                MotionOutcome.NoMotion, 0, 1.0, referenceTiles, referenceTiles, none);
        }

        // ── 3. 候选枚举：任意整数 dy，块描述子滑动 SAD ──
        var maxShift = (int)Math.Min(h - topRows - tile, h * opt.MaxMotionRatio);
        if (maxShift <= 0)
            return new MotionEstimate(MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, 0, none);

        var candidates = new List<MotionCandidate>();

        for (var dy = -maxShift; dy <= maxShift; dy++)
        {
            if (dy == 0) continue;   // 同位置重合，对「位移」没有信息量

            // 位移 dy 之后仍有完整对应块的参考块行区间。
            var rLow = Math.Max(0, CeilDiv(dy, tile));
            var rHigh = Math.Min(rows - 1, (h - topRows - tile + dy) / tile);
            if (rHigh < rLow) continue;

            var span = rHigh - rLow + 1;
            var needed = span * segCols;
            if (needed < 4) continue;   // 支撑块太少，这个候选没有说服力

            long totalDiff = 0;
            var samples = 0;
            var inlierTiles = 0;
            var bands = 0;

            for (var band = 0; band < CoverageBands; band++)
            {
                // 4 带按「参考帧里的块行位置」切分。
                var bLow = rLow + span * band / CoverageBands;
                var bHigh = rLow + span * (band + 1) / CoverageBands - 1;
                if (bHigh < bLow) continue;

                var bandHasInlier = false;

                for (var r = bLow; r <= bHigh; r++)
                {
                    var y0 = topRows + r * tile;
                    var y1 = y0 - dy;

                    // 逐块（而不是逐行）判定 inlier：一个块行里有 segCols 个块，
                    // 它们可以各自对、各自错。按行聚合会让 SupportShare 被 segCols 整除掉。
                    for (var c = 0; c < segCols; c++)
                    {
                        var blockDiff = 0.0;
                        var blockSamples = 0;

                        for (var sr = 0; sr < SubTilesPerAxis; sr++)
                        {
                            for (var sc = 0; sc < SubTilesPerAxis; sc++)
                            {
                                var cell = c * SubTilesPerAxis + sc;
                                var a = SubMean(prevPrefix, subCols, cell, y0 + sr * sub, sub);
                                var b = SubMean(curPrefix, subCols, cell, y1 + sr * sub, sub);
                                var diff = Math.Abs(a - b);
                                totalDiff += (long)(diff > 255.0 ? 255.0 : diff);
                                samples++;
                                blockSamples++;
                                blockDiff += diff;
                            }
                        }

                        if (blockSamples > 0 && blockDiff / blockSamples <= opt.InlierTolerance)
                        {
                            inlierTiles++;
                            bandHasInlier = true;
                        }
                    }
                }

                if (bandHasInlier) bands++;
            }

            if (samples == 0) continue;

            var supportShare = inlierTiles / (double)needed;
            var spatialCoverage = bands / (double)CoverageBands;
            var alignmentError = totalDiff / (double)samples;

            var errorScore = alignmentError >= ErrorScale ? 0.0 : 1.0 - alignmentError / ErrorScale;
            var score = supportShare * SupportWeight
                      + spatialCoverage * CoverageWeight
                      + errorScore * ErrorWeight;

            candidates.Add(new MotionCandidate(
                dy, inlierTiles, supportShare, spatialCoverage, alignmentError, score));
        }

        if (candidates.Count == 0)
        {
            // 位移全被超限规则丢光 → 说不准，绝不硬给位移。
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, 0.0, referenceTiles, 0, none);
        }

        candidates.Sort((a, b) =>
        {
            var c = b.Score.CompareTo(a.Score);
            if (c != 0) return c;
            c = b.InlierTiles.CompareTo(a.InlierTiles);
            if (c != 0) return c;
            // 分数完全并列时优先「位移更小」：更小的位移是更保守的猜测。
            return Math.Abs(a.Dy).CompareTo(Math.Abs(b.Dy));
        });

        if (candidates.Count > opt.MaxCandidates)
        {
            candidates.RemoveRange(opt.MaxCandidates, candidates.Count - opt.MaxCandidates);
        }

        var best = candidates[0];

        // ── 4. 歧义护栏（三个判据都要过，缺一不可）──
        //
        // (a) **周期歧义**：两个「位移明显不同」的候选，误差却几乎一样小
        //     ⇒ 多个位移都说得通 ⇒ 说不准。
        //     这是最本质的判据：周期行内容（等高列表、表格、图标墙、重复代码块）
        //     的真实 dy 与 dy±period 误差**全是 0**，挑「误差最小」等于随机选一个。
        //     **注意这里必须先判**，因为周期内容的 score 会一致地接近 1（高分是危险信号）。
        var ambiguity = FindPeriodicAmbiguity(candidates, opt);
        if (ambiguity is not null)
        {
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, best.Score, referenceTiles,
                best.InlierTiles, candidates);
        }

        // (b) **分不开的冠亚军**：无条件生效，**没有**「分数够高就放行」的豁免。
        //     高分不等于「唯一」——周期内容恰恰是 score 很高但候选并列。
        if (candidates.Count > 1)
        {
            var margin = best.Score - candidates[1].Score;
            if (margin < SeparationMargin)
            {
                return new MotionEstimate(
                    MotionOutcome.Indeterminate, 0, best.Score, referenceTiles,
                    best.InlierTiles, candidates);
            }
        }

        // (c) **绝对误差**：滑动 SAD 对任意帧对都能滑到一个相对更小的位置，
        //     只看相对最小值和 support share，无关内容也会被判成 Motion（那就等于硬拼）。
        //     真正的匹配必须让平均误差落到噪声量级。
        if (best.AlignmentError > opt.MaxAlignmentError)
        {
            return new MotionEstimate(
                MotionOutcome.Indeterminate, 0, best.Score, referenceTiles,
                best.InlierTiles, candidates);
        }

        if (best.Score >= opt.MinConfidence)
        {
            return new MotionEstimate(
                MotionOutcome.Motion, best.Dy, best.Score, referenceTiles,
                best.InlierTiles, candidates);
        }

        // 有候选但不够可信 → **说不准**。
        // **这是最重要的分支**：以前这里会被当成 NoOverlap，自动滚动进而当成「到底」，
        // 导致过早收工。现在明确区分成「说不准」，上层就不会据此收工。
        return new MotionEstimate(
            MotionOutcome.Indeterminate, 0, best.Score, referenceTiles,
            best.InlierTiles, candidates);
    }

    /// <summary>
    /// 构建「每行 × 每个横向子块列」的绿通道均值数组，并对 y 做前缀和：
    /// <c>prefix[y * subCols + cell]</c> = 第 0..y-1 行该子块列的行内均值之和。
    /// </summary>
    private static double[]? BuildCellPrefix(
        ReadOnlySpan<byte> bgra, int stride, int subCols, int usableWidth, int h)
    {
        if (h <= 0 || subCols <= 0) return null;

        var cellWidth = usableWidth / subCols;
        if (cellWidth <= 0) return null;

        var prefix = new double[(h + 1) * subCols];

        for (var y = 0; y < h; y++)
        {
            var rowStart = y * stride;
            var prevRow = y * subCols;
            var thisRow = (y + 1) * subCols;

            for (var c = 0; c < subCols; c++)
            {
                long sum = 0;
                var x0 = c * cellWidth;
                var x1 = x0 + cellWidth;
                for (var x = x0; x < x1; x++)
                {
                    // BGRA 布局：+1 是绿通道，近似亮度，最省又够判别。
                    sum += bgra[rowStart + x * 4 + 1];
                }
                prefix[thisRow + c] = prefix[prevRow + c] + sum / (double)cellWidth;
            }
        }

        return prefix;
    }

    /// <summary>子块（高 sub 行、宽 1 个 cell）的均值：任意行起点 O(1)。</summary>
    private static double SubMean(double[] prefix, int subCols, int cell, int yStart, int sub)
    {
        var bottom = (yStart + sub) * subCols + cell;
        var top = yStart * subCols + cell;
        return (prefix[bottom] - prefix[top]) / sub;
    }

    /// <summary>
    /// 找「周期歧义」：一个与冠军**位移明显不同**、但**误差同样近乎为零**的候选。
    ///
    /// 判据是**语义**的，不是分数的：如果「放在 A 处」和「放在 B 处」在像素上都**完美**成立，
    /// 那就无法判定到底滚了多远，必须说「说不准」。
    /// 周期内容天然满足：实测 period=45、真实 shift=60 时，
    /// dy=15 / -30 / 60 / -75 / 105 / -120 六个位移的误差全部是 0.0000。
    ///
    /// 特意不看 score：周期内容的 score 一致并列 1.00000，用它比较分不开；
    /// 而绝对误差是「这个位移到底对不对」的直接证据。
    /// 也特意要求「近乎为零」（而不是「两个误差差得不多」）：
    /// 正常内容的次佳候选误差会立刻拉开到 1.8 以上，只有真正的周期结构才是精确 0。
    /// </summary>
    private static MotionCandidate? FindPeriodicAmbiguity(
        List<MotionCandidate> candidates, TileMotionOptions opt)
    {
        if (candidates.Count < 3) return null;

        var best = candidates[0];

        // 冠军必须**本身**就是完美对齐，才谈得上「另有完美解释」。
        if (best.AlignmentError > opt.MaxPeriodicAmbiguity) return null;

        // 统计「位移彼此明显不同、且误差都近乎为零」的候选个数。
        // 正常内容只有**一个**（实测非周期 dy=64：次佳误差 1.8328，早就拉开了）；
        // 周期内容有**好几个**（实测 period=45 时 15/-30/60/-75/105/-120 全是 0.0000）。
        var distinctPerfect = new List<int> { best.Dy };

        foreach (var other in candidates.Skip(1))
        {
            if (other.AlignmentError > opt.MaxPeriodicAmbiguity) break;   // 已按分数排序，后面只会更差

            var farEnough = true;
            foreach (var dy in distinctPerfect)
            {
                if (Math.Abs(other.Dy - dy) < opt.PeriodicMinDistance) { farEnough = false; break; }
            }

            if (farEnough)
            {
                distinctPerfect.Add(other.Dy);
                if (distinctPerfect.Count >= 2) return other;
            }
        }

        return null;
    }

    /// <summary>
    /// 两帧的块描述子是否逐块、逐分量完全相同（用来判定「确实没动」）。
    /// </summary>
    private static bool DescriptorsMatch(
        double[] prevPrefix, double[] curPrefix, int subCols,
        int sub, int tile, int topRows, int rows)
    {
        for (var r = 0; r < rows; r++)
        {
            var y = topRows + r * tile;
            for (var c = 0; c < subCols; c++)
            {
                for (var sr = 0; sr < SubTilesPerAxis; sr++)
                {
                    var a = SubMean(prevPrefix, subCols, c, y + sr * sub, sub);
                    var b = SubMean(curPrefix, subCols, c, y + sr * sub, sub);
                    // 半个灰度级：抗浮点累加噪声，又足够严到「真没动」才通过。
                    if (Math.Abs(a - b) > 0.5) return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// 参考帧的**纵向细节量**：相邻块行之间子块均值的平均绝对差。
    /// 太低说明这一帧纵向几乎没有纹理（纯色、大片空白），判不出真位移。
    /// </summary>
    private static double VerticalDetail(
        double[] prefix, int subCols, int segCols, int sub, int tile, int topRows, int rows)
    {
        if (rows < 2) return 0.0;

        var sum = 0.0;
        var n = 0;

        for (var r = 1; r < rows; r++)
        {
            var y = topRows + r * tile;
            var yPrev = topRows + (r - 1) * tile;

            for (var sr = 0; sr < SubTilesPerAxis; sr++)
            {
                for (var sc = 0; sc < segCols * SubTilesPerAxis; sc++)
                {
                    var a = SubMean(prefix, subCols, sc, y + sr * sub, sub);
                    var b = SubMean(prefix, subCols, sc, yPrev + sr * sub, sub);
                    sum += Math.Abs(a - b);
                    n++;
                }
            }
        }

        return n > 0 ? sum / n : 0.0;
    }

    /// <summary>向上取整的整数除法（dy 为负时向零取整，不能把区间算错）。</summary>
    private static int CeilDiv(int a, int b)
        => b <= 0 ? 0 : (a >= 0 ? (a + b - 1) / b : -((-a) / b));
}

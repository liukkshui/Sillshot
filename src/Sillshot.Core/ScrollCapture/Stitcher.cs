namespace Sillshot.Core.ScrollCapture;

/// <summary>一次拼接的结果状态。</summary>
public enum StitchStatus
{
    /// <summary>第一帧：建立画布。</summary>
    FirstFrame,

    /// <summary>拼接成功并已贴帧。</summary>
    Ok,

    /// <summary>没有达到阈值的重叠：这帧不可信，不贴。</summary>
    NoOverlap,

    /// <summary>已达高度上限：不贴。</summary>
    HeightLimit,
}

/// <summary>
/// 拼接结果。dy 是本次向上滚动的行数（&gt;0 表示内容下移）。
///
/// <see cref="OverlapIsExact"/> 区分「实测重叠」与「推测重叠」：
/// 主通道的重叠是 LCS 真的匹配出来的长度（精确）；
/// 块级兜底的重叠只是 <c>h - |dy|</c> 算出来的推测值（**不精确**）。
/// 这个位专门用来挡住「推测值被当成实测值拿去做滚轮步长标定」——
/// 标定错了会让后续轮次越滚越偏。
/// </summary>
public readonly record struct StitchResult(
    StitchStatus Status, int Dy, int OverlapRows, int ContentHeight, bool OverlapIsExact = true);

/// <summary>
/// 长截图拼接器（v0.4.0）。
///
/// 算法照 jietuba 的 <c>rust_libs/longstitch</c>：
/// 1. 每帧算**行哈希**（<see cref="RowHash"/>），把二维像素匹配降成一维序列匹配；
/// 2. 用 **LCS** 找两帧的重叠段，取前若干个候选（<see cref="RowSequenceMatch"/>）；
/// 3. **多候选纠错**：优先选「贴完不会让图变短」的候选——变短意味着匹配到了更上面
///    的内容，通常是回滚或误匹配，硬贴会把已有内容截掉；
/// 4. **只从画面尾部找重叠**：正常向下滚动时，上一帧的末尾一定出现在新帧的开头，
///    这样搜索空间小、也不会匹配到页面中部的重复内容。
///
/// 与本项目上一版的 SAD 方案相比，这里不再需要「score 阈值」——
/// 行哈希按 8 归并后天然抗噪，匹配长度本身就是置信度。
/// </summary>
public sealed class Stitcher
{
    /// <summary>右侧要排除的列数占宽度的比例：滚动条通常就在这一带。</summary>
    private const double IgnoreRightRatio = 0.06;

    /// <summary>候选数量：多了稳，但每个都要做像素拼接判断。</summary>
    private const int TopCandidateCount = 5;

    private readonly int _w;
    private readonly ScrollCaptureOptions _options;
    private readonly int _ignoreRightPixels;

    private byte[] _canvas = Array.Empty<byte>();
    private int _canvasRows;
    private int _contentH;
    private int _offset;
    private int _frameH;
    private byte[]? _lastFrame;

    public Stitcher(int width, ScrollCaptureOptions? options = null)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), $"宽度必须为正：{width}");
        _w = width;
        _options = options ?? new ScrollCaptureOptions();
        _ignoreRightPixels = (int)(width * IgnoreRightRatio);
    }

    public int ContentHeight => _contentH;

    public int Offset => _offset;

    /// <summary>
    /// 上一轮被采纳的 dy（惯性先验）。自动滚动时位移是渐进的，
    /// 先试它命中率很高，可以跳过整个 LCS（那是每帧最贵的一步）。
    /// 符号与返回值里的 dy 一致：&gt;0 表示内容向上移（往下翻）。
    /// </summary>
    public int LastDy { get; private set; }

    /// <summary>
    /// 最近一次兜底估计的结论（诊断用，只读）。
    /// 只在主通道判不出、兜底真的跑过时才更新；否则为 <c>null</c>。
    ///
    /// 为什么加它：<see cref="MotionOutcome.Indeterminate"/> 与
    /// <see cref="MotionOutcome.NoMotion"/> 在 <see cref="StitchResult"/> 层都表现为
    /// <c>NoOverlap</c>，日志里分不开。有了它，调用方就能打一行
    /// 「这次是说不准，还是确实没动」，不影响任何公开契约。
    /// </summary>
    public MotionEstimate? LastFallbackEstimate { get; private set; }

    public int MaxCanvasHeight =>
        ScrollGeometry.MaxCanvasHeight(_w, _options.MaxCanvasHeight);

    /// <summary>
    /// 追加一帧（BGRA，宽必须等于构造时的宽度）。
    /// <see cref="StitchStatus.NoOverlap"/> / <see cref="StitchStatus.HeightLimit"/> 时画布完全不动。
    /// </summary>
    public StitchResult Append(ReadOnlySpan<byte> frame)
    {
        if (frame.Length == 0) throw new ArgumentException("帧为空", nameof(frame));
        if (frame.Length % (_w * 4) != 0)
            throw new ArgumentException($"帧长度 {frame.Length} 不是宽度 {_w} 的整数行", nameof(frame));

        var h = frame.Length / (_w * 4);

        if (_frameH == 0)
        {
            _frameH = h;
            EnsureCapacity(h);
            frame.CopyTo(new Span<byte>(_canvas, 0, frame.Length));
            _contentH = h;
            _offset = 0;
            _lastFrame = frame.ToArray();
            return new StitchResult(StitchStatus.FirstFrame, 0, h, _contentH);
        }

        if (h != _frameH)
            throw new ArgumentException($"帧高 {h} 与首帧 {_frameH} 不一致", nameof(frame));

        var cur = frame.ToArray();
        var match = FindOverlap(_lastFrame!, cur);

        if (match is null)
        {
            return new StitchResult(StitchStatus.NoOverlap, 0, 0, _contentH);
        }

        var (dy, startJ, overlap, overlapExact) = match.Value;

        // dy 已经是「新帧顶端相对上一帧顶端的位移」（FindOverlap 里算好了）。
        var newTop = _offset + dy;

        var newBottom = newTop + h;
        if (newBottom > MaxCanvasHeight)
        {
            return new StitchResult(StitchStatus.HeightLimit, 0, overlap, _contentH, overlapExact);
        }

        if (newBottom > _contentH)
        {
            var copySrcStart = Math.Max(0, _contentH - newTop);
            var rows = h - copySrcStart;
            if (rows > 0)
            {
                EnsureCapacity(newBottom);
                var src = new ReadOnlySpan<byte>(cur, copySrcStart * _w * 4, rows * _w * 4);
                src.CopyTo(new Span<byte>(_canvas, _contentH * _w * 4, rows * _w * 4));
                _contentH = newBottom;
            }
        }

        // dy 就是本次位移（>0 表示内容向下滚了），已在 FindOverlap 算好
        _offset = Math.Max(0, newTop);

        // 惯性先验：记下这一轮被采纳的位移。回滚时它会是负值，
        // 下一轮先验就指向正确的方向（不会永远只试「往前」）。
        LastDy = dy;

        _lastFrame = cur;
        return new StitchResult(StitchStatus.Ok, dy, overlap, _contentH, overlapExact);
    }

    /// <summary>生成最终位图（已 Freeze）。</summary>
    public System.Windows.Media.Imaging.BitmapSource ToBitmap()
    {
        if (_contentH <= 0) throw new InvalidOperationException("还没有任何内容");

        var bmp = new System.Windows.Media.Imaging.WriteableBitmap(
            _w, _contentH, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
        bmp.WritePixels(
            new System.Windows.Int32Rect(0, 0, _w, _contentH), _canvas, _w * 4, 0);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// 在上一帧尾部与新帧之间找重叠。返回 (startI, startJ, overlap) 或 null。
    ///
    /// v0.4.1 只做**增强**，主通道（行分段哈希 + LCS 多候选 + 覆盖分散 + 像素校验）
    /// 一个字都没改：
    /// - 入口处多一个**惯性先验**短路（自动滚动稳态时省掉最贵的 LCS）；
    /// - 出口处多一个**块级运动估计兜底**（主通道判不出时才有机会生效）。
    /// 两条都受 <see cref="ScrollCaptureOptions"/> 的开关控制，可一键退回 v0.4.0 行为。
    /// </summary>
    private (int StartI, int StartJ, int Overlap, bool Exact)? FindOverlap(byte[] prev, byte[] cur)
    {
        var h = _frameH;

        // 新帧顶部可能有固定标题栏：按帧高的比例跳过，避免它把匹配带偏。
        var skipTop = (int)(h * _options.IgnoreTopRatio);
        if (skipTop >= h) skipTop = 0;

        // ── 增强 1：惯性先验（在 LCS 之前短路）──
        // 自动滚动稳态下每轮位移几乎相同，上一轮的 dy 就是最好的猜测。
        //
        // **审阅轮的三处加强**（原实现只看 Error < 6.0，在重复行内容上会失效）：
        // 1. **必须同时开 EnableTileFallback**：这样 `EnableTileFallback=false`
        //    就是真正的一键退回 v0.4.0（否则只关一个开关，惯性先验还在悄悄改行为）。
        // 2. **不能只看误差**：周期 60 的重复行内容上 `Refine(P, P, guess=60)` 误差是 0，
        //    静止画面会被算成「完美对齐 60」。所以还要求命中结果与上一轮位移**同号且接近**
        //    —— 惯性先验的语义本来就是「这次大概还滚了差不多远」，不是「误差小就采纳」。
        // 3. **必须过「不变短」检查**（简报明确要求）：`priorTop + h >= _contentH`。
        //    只有新帧底端真的够到/超过现有底部，才算「前进」；否则这次「命中」
        //    可能只是把回滚或静止错认成前进。
        if (_options.EnableTileFallback && _options.EnableInertialPrior && LastDy != 0)
        {
            var prior = AlignmentRefiner.Refine(prev, cur, _w, _ignoreRightPixels, LastDy, searchRows: 2);

            // **歧义检查（Critical 2 的关键）**：
            // 如果「不动」（dy=0）也一样能完美解释这对帧，那按先验动就没有依据。
            // 周期 60 的重复行内容上，`Refine(P, P, guess=60)` 与 `Refine(P, P, guess=0)`
            // 误差**都是 0** —— 只看误差大小，会把静止画面当成又滚了 60 行。
            // 这条检查是必需的：Error<6.0 这个判据隐含「误差小 ⇒ 不太可能是巧合」，
            // 而重复行内容里误差恒为 0，该假设根本不成立。
            var atZero = AlignmentRefiner.Refine(prev, cur, _w, _ignoreRightPixels, 0, searchRows: 0);

            if (prior.Error < InertialPriorMaxError
                && atZero.Error > prior.Error + InertiaAmbiguityMargin
                && prior.Dy != 0
                && Math.Sign(prior.Dy) == Math.Sign(LastDy)
                && Math.Abs(prior.Dy - LastDy) <= InertiaToleranceRows)
            {
                var priorTop = _offset + prior.Dy;
                var predictedBottom = priorTop + h;

                // 简报要求的「不变短」检查：贴上去必须真的把画布往下推。
                if (priorTop >= 0 && predictedBottom >= _contentH)
                {
                    var priorOverlap = (int)Math.Max(0, h - Math.Abs(prior.Dy));
                    if (priorOverlap > 0) return (prior.Dy, skipTop, priorOverlap, true);
                }
            }
        }

        // 用**分段均值哈希**做主匹配通道：把整行切成 32 段各求均值（每通道按 8 归并）。
        // 既抗住真实界面重绘带来的 ±几级像素差，又比「整行单一均值」少几个数量级的碰撞概率。
        // 逐像素指纹太严格——真实窗口滚动后同一行像素并非完全相等，
        // 用它做主通道会找不到重叠（实测记事本只匹配到 33 行，等于拼不动）。
        var curHashes = RowHash.ComputeRowSegmentHashes(cur, _w, skipTop, h, _ignoreRightPixels);

        // 上一帧：只搜尾部两个帧高的窗口（正常滚动时重叠就在末尾）。
        // 取两个帧高是为了容忍「回滚」——往回滚时重叠位置会更靠前。
        var tailStart = Math.Max(0, h - h * 2);
        var prevHashes = RowHash.ComputeRowSegmentHashes(prev, _w, tailStart, h, _ignoreRightPixels);

        if (curHashes.Length == 0 || prevHashes.Length == 0) return null;

        var candidates = RowSequenceMatch.FindTopCommonRuns(
            prevHashes, curHashes, _options.MinOverlapRatio, TopCandidateCount);

        if (candidates.Count == 0) return null;

        // 坐标换算：
        //   prevHashes[i] = 上一帧第 (tailStart + i) 行；curHashes[j] = 新帧第 (skipTop + j) 行。
        // 若 prev[p] == cur[q]，则画布行 (_offset + p) 对应新帧第 q 行，
        // 所以新帧顶端落在画布中的位置 = _offset + p - q。
        //
        // 打分接受（思路照 snow-apps 的 CandidateDiagnostics）：
        // 光「匹配够长」不足以说明这是真的滚动，必须同时满足三条：
        //   1) 匹配行占可用行数的比例够高（weighted share）
        //   2) 匹配在画面里**空间分散**（不止挤在某一处，否则是重复内容撞上）
        //   3) 对齐后相邻行确实一致（像素校验）
        // 三条不全满足就明确返回「没有可信运动」，**不要**退而求其次地返回一个假位移——
        // 那个假位移会被上层当成「滚不动 = 到底」，正是自动滚动过早收工的根因。
        var maxTopSlack = (int)(h * 0.20);

        foreach (var cand in candidates)
        {
            var p = tailStart + cand.Start1;
            var q = skipTop + cand.Start2;
            var newTop = _offset + p - q;

            if (newTop < 0) continue;
            if (newTop < _offset - maxTopSlack) continue;

            // 1) 覆盖率：重叠必须占「上一帧可用区」的相当一部分。
            var availableRows = prevHashes.Length - (tailStart - 0);
            var share = cand.Length / (double)Math.Max(1, availableRows);
            if (share < MinInlierShare) continue;

            // 2) 空间分散：把重叠区切成 4 段，要求至少 3 段逐行都一致。
            if (!VerifyCoverageAcrossBands(prev, cur, p, q, cand.Length, MinBandPass)) continue;

            // 3) 像素校验。
            if (!VerifyByPixels(prev, cur, p, q, cand.Length)) continue;

            var predictedBottom = newTop + h;
            if (predictedBottom >= _contentH)
            {
                return (newTop - _offset, q, cand.Length, true);
            }
        }

        // 走到这里说明「没有可信的前进候选」。但这不等于「画面没动」——
        // 也可能是往回滚了（回滚时新帧顶端会高于上一帧，newTop < _offset）。
        // 只有**确实检测到向上位移且像素对得上**时，才当作回滚返回；
        // 否则明确返回 null，让上层知道"这一帧没有可用的运动证据"。
        foreach (var cand in candidates)
        {
            var p = tailStart + cand.Start1;
            var q = skipTop + cand.Start2;
            var newTop = _offset + p - q;

            if (newTop < 0) continue;               // 不能跑到画布外上方
            if (newTop >= _offset) continue;        // 不是回滚方向
            // 回滚距离不设上限：用户可能一口气滚回好几屏。只要像素对得上就接受，
            // 因为回滚**只移动视图、不贴帧**，即使判断错也不会破坏已拼内容。
            if (cand.Length / (double)Math.Max(1, prevHashes.Length) < MinInlierShare) continue;
            if (!VerifyCoverageAcrossBands(prev, cur, p, q, cand.Length, MinBandPass)) continue;
            if (!VerifyByPixels(prev, cur, p, q, cand.Length)) continue;

            return (newTop - _offset, q, cand.Length, true);
        }

        // ── 增强 2：块级运动估计兜底（二路通道）──
        // 主通道判不出可信运动 → 用块级（二维网格）估计器再判一次。
        // 只有它明确给出「可信 Motion」时才采纳；Indeterminate / NoMotion 一律仍返回 null，
        // 保持「拼不上就明确说拼不上」的既有契约（**绝不能硬拼**）。
        // 这正是本次优化的核心区分：Indeterminate 不等于 NoMotion，更不等于「到底」。
        if (_options.EnableTileFallback)
        {
            var est = TileMotionEstimator.Estimate(
                prev, cur, _w, _ignoreRightPixels,
                (int)(h * _options.IgnoreTopRatio), _options.TileMotion);

            // 记下来供诊断日志读（Indeterminate 与 NoMotion 在 StitchResult 层都变成 NoOverlap）。
            LastFallbackEstimate = est;

            if (est.Outcome == MotionOutcome.Motion && est.Dy != 0)
            {
                // 块级估计已经是整数行精度，这里再细化一次只为把它锁到「局部最优」，
                // 不再允许挪出 ±3 行（超出就不是这个候选了）。
                // 注意符号：估计器的 dy 与主通道一致（>0 = 内容向上移 = 新帧更靠下）。
                var refined = AlignmentRefiner.Refine(
                    prev, cur, _w, _ignoreRightPixels, est.Dy, searchRows: 3);
                var dy = refined.Dy;

                // 兜底面对的画面本来就没那么「干净」（主通道正是因此在像素校验上否掉的），
                // 所以这里不要求极低的误差，只守住「新帧顶端不能跑到画布外」这一关。
                var fallbackTop = _offset + dy;
                if (fallbackTop >= 0)
                {
                    var overlapGuess = Math.Max(0, h - Math.Abs(dy));
                    return (dy, skipTop, overlapGuess, false);   // 块级兜底的重叠是推测值，不是实测
                }
            }
        }

        return null;
    }

    /// <summary>惯性先验短路的最大平均误差：超过就认为这一轮变了，老实走主通道。</summary>
    private const double InertialPriorMaxError = 6.0;

    /// <summary>
    /// 惯性先验允许的位移偏差（行）。短路命中的 dy 与上一轮 LastDy 相差超过它就放弃短路。
    /// 惯性先验的语义是「这次大概还滚了差不多远」；偏差太大说明不是稳态滚动，
    /// 交给主通道重新判更安全。取 6 行：够容纳滚轮标定的微小抖动，又挡得住「静止被当成前进」。
    /// </summary>
    private const int InertiaToleranceRows = 6;

    /// <summary>
    /// 惯性先验必须比「不动」这个解释**明显更好**，才允许短路。
    ///
    /// 为什么需要它：`Error &lt; 6.0` 这条判据隐含假设「误差小 ⇒ 不太可能是巧合」，
    /// 但在重复行/周期内容上误差**恒为 0**。若不比较「dy=0 是否也一样好」，
    /// 静止画面会被当成「又滚了一个 LastDy」。取 1.0：要求先验解释至少比不动好 1 级灰度。
    /// </summary>
    private const double InertiaAmbiguityMargin = 1.0;

    /// <summary>重叠至少要占上一帧可用行数的这个比例。</summary>
    private const double MinInlierShare = 0.35;

    /// <summary>空间分散校验：分几段检查、至少几段要通过。</summary>
    private const int BandCount = 4;
    private const int MinBandPass = 3;

    /// <summary>
    /// 把重叠区沿纵向切成若干段，逐段核对「prev 与 cur 对应行是否一致」。
    ///
    /// 为什么需要它：重复内容（空白行、重复的列表项）会让某一处看起来匹配得很好，
    /// 但那种匹配**只集中在局部**。真实滚动时整段重叠区都应当一致。
    /// snow-apps 用「inlier_tiles ≥ 4」表达同一件事。
    /// </summary>
    private bool VerifyCoverageAcrossBands(byte[] prev, byte[] cur, int p, int q, int len, int minPass)
    {
        if (len < BandCount) return false;

        var bandLen = len / BandCount;
        var passed = 0;

        for (var band = 0; band < BandCount; band++)
        {
            var start = band * bandLen;
            var count = Math.Min(bandLen, len - start);
            if (count <= 0) break;

            // 每段抽 6 行，逐行比对整行的分段哈希。
            var rows = Math.Min(6, count);
            var ok = 0;
            for (var r = 0; r < rows; r++)
            {
                var rowInBand = start + (rows == 1 ? 0 : r * (count - 1) / (rows - 1));
                var prevRow = p + rowInBand;
                var curRow = q + rowInBand;
                if (prevRow >= _frameH || curRow >= _frameH) break;

                var prevHash = RowHash.RowSegmentHash(
                    new ReadOnlySpan<byte>(prev, prevRow * _w * 4, _w * 4), _w - _ignoreRightPixels);
                var curHash = RowHash.RowSegmentHash(
                    new ReadOnlySpan<byte>(cur, curRow * _w * 4, _w * 4), _w - _ignoreRightPixels);

                if (prevHash == curHash) ok++;
            }

            if (ok >= rows - 1) passed++;   // 允许该段有 1 行误差（重绘）
        }

        return passed >= minPass;
    }

    /// <summary>
    /// 像素级校验：比较 prev[p..p+len) 与 cur[q..q+len) 的逐像素差异。
    /// 只抽样（每 8 行取一行、每 16 像素取一点），够判断又足够快。
    /// </summary>
    private bool VerifyByPixels(byte[] prev, byte[] cur, int p, int q, int len)
    {
        var w = _w;
        if (len <= 0) return false;

        // 只比较**有效宽度**：右侧滚动条每帧都在变，把它算进像素校验会让真实匹配被否掉。
        // （与主匹配通道的 _ignoreRightPixels 保持同一口径。）
        var usableWidth = Math.Max(1, w - _ignoreRightPixels);

        // 抽样行数至少 4 行，才能挡住"只对上一两行"的假候选。
        var rowStep = Math.Max(1, len / 12);
        var colStep = 16;

        long totalDiff = 0;
        long totalSamples = 0;

        for (var k = 0; k < len; k += rowStep)
        {
            var prevRow = (p + k) * w * 4;
            var curRow = (q + k) * w * 4;
            if (prevRow + w * 4 > prev.Length || curRow + w * 4 > cur.Length) break;

            for (var x = 0; x < usableWidth; x += colStep)
            {
                var i = prevRow + x * 4;
                var j = curRow + x * 4;
                // 用绿色通道近似亮度，足够判断"是不是同一行内容"。
                totalDiff += Math.Abs(prev[i + 1] - cur[j + 1]);
                totalSamples++;
            }
        }

        if (totalSamples == 0) return false;

        // 平均差 < 12 级（0~255）算同一内容。真实重绘造成的差异通常在个位数。
        return totalDiff / (double)totalSamples < 12.0;
    }

    private void EnsureCapacity(int rows)
    {
        if (rows <= _canvasRows) return;

        var newRows = Math.Max(rows, Math.Max(64, _canvasRows * 2));
        var newBuf = new byte[newRows * _w * 4];
        if (_canvas.Length > 0)
        {
            Buffer.BlockCopy(_canvas, 0, newBuf, 0, _canvasRows * _w * 4);
        }
        _canvas = newBuf;
        _canvasRows = newRows;
    }
}

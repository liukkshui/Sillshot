namespace Hangline.Core.ScrollCapture;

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

/// <summary>拼接结果。dy 是本次向上滚动的行数（&gt;0 表示内容下移）。</summary>
public readonly record struct StitchResult(
    StitchStatus Status, int Dy, int OverlapRows, int ContentHeight);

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

        var (dy, startJ, overlap) = match.Value;

        // dy 已经是「新帧顶端相对上一帧顶端的位移」（FindOverlap 里算好了）。
        var newTop = _offset + dy;

        var newBottom = newTop + h;
        if (newBottom > MaxCanvasHeight)
        {
            return new StitchResult(StitchStatus.HeightLimit, 0, overlap, _contentH);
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

        _lastFrame = cur;
        return new StitchResult(StitchStatus.Ok, dy, overlap, _contentH);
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
    /// </summary>
    private (int StartI, int StartJ, int Overlap)? FindOverlap(byte[] prev, byte[] cur)
    {
        var h = _frameH;

        // 新帧顶部可能有固定标题栏：按帧高的比例跳过，避免它把匹配带偏。
        var skipTop = (int)(h * _options.IgnoreTopRatio);
        if (skipTop >= h) skipTop = 0;

        // 行指纹而不是均值哈希：均值只有 32 个灰度档（256/8），
        // 长图拼到上千行时必然碰撞，会匹配到错误的行、把回滚误判成前进。
        // 逐像素指纹几乎不碰撞，代价是每行多算几次乘法（可忽略）。
        var curHashes = RowHash.ComputeRowFingerprints(cur, _w, skipTop, h, _ignoreRightPixels);

        // 上一帧：只搜尾部两个帧高的窗口（正常滚动时重叠就在末尾）。
        // 取两个帧高是为了容忍「回滚」——往回滚时重叠位置会更靠前。
        var tailStart = Math.Max(0, h - h * 2);
        var prevHashes = RowHash.ComputeRowFingerprints(prev, _w, tailStart, h, _ignoreRightPixels);

        if (curHashes.Length == 0 || prevHashes.Length == 0) return null;

        var candidates = RowSequenceMatch.FindTopCommonRuns(
            prevHashes, curHashes, _options.MinOverlapRatio, TopCandidateCount);

        if (candidates.Count == 0) return null;

        // 坐标换算（容易错，写清楚）：
        //   prevHashes[i]  = 上一帧第 (tailStart + i) 行
        //   curHashes[j]   = 新帧第 (skipTop + j) 行
        // 匹配成立表示 prev[Start1+k] == cur[skipTop+Start2+k]，
        // 也就是说「新帧的顶端」对应到上一帧的第 (Start1 - Start2 - skipTop - tailStart) 行之外，
        // 统一用画布坐标：overlapStartInCanvas = _offset + tailStart + Start1，
        // 而新帧顶端 = overlapStartInCanvas - (skipTop + Start2)。
        foreach (var cand in candidates)
        {
            var overlapTopInCanvas = _offset + tailStart + cand.Start1;
            var newTop = overlapTopInCanvas - (skipTop + cand.Start2);
            if (newTop < 0) continue;   // 越界候选，跳过

            var predictedBottom = newTop + h;
            if (predictedBottom >= _contentH)
            {
                return (newTop - _offset, skipTop + cand.Start2, cand.Length);
            }
        }

        // 都不满足（典型是回滚）：用最长的那段，只移动视图、不缩短内容。
        var longest = candidates[0];
        var topForLongest = _offset + tailStart + longest.Start1 - (skipTop + longest.Start2);
        if (topForLongest < 0) topForLongest = 0;
        return (topForLongest - _offset, skipTop + longest.Start2, longest.Length);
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

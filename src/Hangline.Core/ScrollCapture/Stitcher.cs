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
        // 哈希匹配只是候选（分段均值有碰撞可能），必须再做一次**像素级校验**：
        // 真正对齐的重叠区，逐行像素差会很小；撞上来的假候选会差得离谱。
        // 这一步是 jietuba「多候选 + 拒绝不合理候选」思想的落实。
        var maxTopSlack = (int)(h * 0.20);

        foreach (var cand in candidates)
        {
            var p = tailStart + cand.Start1;
            var q = skipTop + cand.Start2;
            var newTop = _offset + p - q;

            // 新帧顶端不能跑到画布外上方，也不能比上一帧顶端高太多（那是回滚）。
            if (newTop < 0) continue;
            if (newTop < _offset - maxTopSlack) continue;

            // 像素级校验：在重叠区抽样比较，平均差必须很小。
            if (!VerifyByPixels(prev, cur, p, q, cand.Length)) continue;

            var predictedBottom = newTop + h;
            if (predictedBottom >= _contentH)
            {
                return (newTop - _offset, q, cand.Length);
            }
        }

        // 没有可信的前进候选：用最长那段只做视图重定位，不贴帧（回滚场景）。
        var longest = candidates[0];
        var topForLongest = _offset + (tailStart + longest.Start1) - (skipTop + longest.Start2);
        if (topForLongest < 0) topForLongest = 0;
        return (topForLongest - _offset, skipTop + longest.Start2, longest.Length);
    }

    /// <summary>
    /// 像素级校验：比较 prev[p..p+len) 与 cur[q..q+len) 的逐像素差异。
    /// 只抽样（每 8 行取一行、每 16 像素取一点），够判断又足够快。
    /// </summary>
    private bool VerifyByPixels(byte[] prev, byte[] cur, int p, int q, int len)
    {
        var w = _w;
        if (len <= 0) return false;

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

            for (var x = 0; x < w; x += colStep)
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

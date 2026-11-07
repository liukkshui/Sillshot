namespace Hangline.Core.ScrollCapture;

using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

/// <summary>一次拼接的结果状态。</summary>
public enum StitchStatus
{
    /// <summary>第一帧：建立 canvas，无需匹配。</summary>
    FirstFrame,

    /// <summary>匹配成功并已贴帧。</summary>
    Ok,

    /// <summary>位移低于 minShift：视为没滚动，不贴帧。</summary>
    NoShift,

    /// <summary>匹配失败（score 超阈）：不贴帧。</summary>
    Failed,

    /// <summary>已达高度上限：不贴帧。</summary>
    HeightLimit,
}

/// <summary>一次 <see cref="Stitcher.Append"/> 的结果。</summary>
public readonly record struct StitchResult(
    StitchStatus Status,
    int Dy,
    double Score,
    int ContentHeight);

/// <summary>
/// 长截图拼接核心（v0.4.0）。纯逻辑：只吃 BGRA 字节数组，不碰屏幕、不碰 Win32。
///
/// 设计（对照 <c>docs/scroll-capture-spec-prompt.md</c> §8）：
/// - 用**可增长的 BGRA 缓冲区**当画布，不用 BitmapSource 反复重绘（那是 O(n²)）。
/// - 两帧求位移用**两级 SAD 搜索**：先 8×8 降采样粗搜，再在原分辨率精修 ±8px。
/// - 只取**中间 80% 列**参与匹配，排除滚动条 / 固定侧边栏 / 浮动按钮。
///
/// 三条铁律（不可违反）：
/// 1. <c>dy ≈ 0</c> 返回 <see cref="StitchStatus.NoShift"/> —— 相同帧的 score 恒为 0，
///    若不排除会变成伪最优解。
/// 2. 回滚（<c>dy &lt; 0</c>）**只移动视图偏移，绝不缩短已拼内容**。
/// 3. score 超阈返回 <see cref="StitchStatus.Failed"/> 且**不贴帧** —— 硬拼会产出
///    错位/撕裂的长图，且用户很难发现。
/// </summary>
public sealed class Stitcher
{
    private readonly int _w;
    private readonly ScrollCaptureOptions _options;

    /// <summary>canvas 像素缓冲（BGRA32，top-down）。容量按需翻倍增长。</summary>
    private byte[] _canvas = Array.Empty<byte>();

    private int _canvasRows;      // 已分配的 canvas 行数
    private int _contentH;        // 已确定的实际内容高度
    private int _offset;          // 当前视图顶端在 canvas 坐标中的 y
    private int _frameH;          // 帧高（首帧定下后固定）
    private byte[]? _lastGoodFrame;

    public Stitcher(int width, ScrollCaptureOptions? options = null)
    {
        if (width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), $"宽度必须为正：{width}");
        _w = width;
        _options = options ?? new ScrollCaptureOptions();
    }

    /// <summary>已确定的实际内容高度。</summary>
    public int ContentHeight => _contentH;

    /// <summary>当前视图顶端在 canvas 坐标中的 y。</summary>
    public int Offset => _offset;

    /// <summary>实际生效的长图高度上限（用户的设置与像素预算取小）。</summary>
    public int MaxCanvasHeight =>
        ScrollGeometry.MaxCanvasHeight(_w, _options.MaxCanvasHeight);

    /// <summary>
    /// 追加一帧。帧必须是 BGRA32、宽 = 构造时给的宽度、高在首帧后固定。
    /// 返回本次结果；<see cref="StitchStatus.Failed"/> / <see cref="NoShift"/> /
    /// <see cref="HeightLimit"/> 时 canvas 一个像素都不会被改。
    /// </summary>
    public StitchResult Append(ReadOnlySpan<byte> frame)
    {
        if (frame.Length == 0)
            throw new ArgumentException("帧为空", nameof(frame));
        if (frame.Length % (_w * 4) != 0)
            throw new ArgumentException(
                $"帧长度 {frame.Length} 不是宽度 {_w} 的整数行", nameof(frame));

        var h = frame.Length / (_w * 4);

        // 首帧：建立 canvas，不需要匹配。
        if (_frameH == 0)
        {
            _frameH = h;
            EnsureCapacity(h);
            Buffer.BlockCopy(frame.ToArray(), 0, _canvas, 0, frame.Length);
            _contentH = h;
            _offset = 0;
            _lastGoodFrame = frame.ToArray();
            return new StitchResult(StitchStatus.FirstFrame, 0, 0.0, _contentH);
        }

        // 首帧定下行高后，高度变化的帧一律拒绝：canvas 无法容纳另一种行距。
        if (h != _frameH)
            throw new ArgumentException(
                $"帧高 {h} 与首帧 {_frameH} 不一致，canvas 无法拼接", nameof(frame));

        var minShift = Math.Max(_options.MinShiftPx, (int)(h * _options.MinShiftRatio));
        var maxShift = h - (int)(h * _options.MinOverlapRatio);

        var (dy, score) = FindShift(_lastGoodFrame!, frame.ToArray(), minShift, maxShift);

        // 铁律 1：位移低于 minShift → 没滚动，不贴帧。
        //
        // 「没滚动」必须**位移小且分数低**两个条件同时成立：
        //   a) 画面彻底没动 —— 位移小、score 低（真实匹配，只是没滚）；
        //   b) 内容换了但位移很小（加载中、局部刷新）—— 位移小、score 高。
        // 主搜索把 |d| < minShift 全部排除了，所以这里单独测一次小位移区间，
        // 报出**真实**的抖动位移与分数，而不是粗搜区间内的次优解。
        //
        // 只有 a) 才是 NoShift；b) 和「大位移但对不上」（噪声帧）都必须是 Failed。
        var (smallDy, smallScore) = FindSmallShift(_lastGoodFrame!, frame.ToArray(), minShift, h);

        if (Math.Abs(smallDy) < minShift && smallScore <= _options.ScoreThreshold)
        {
            return new StitchResult(StitchStatus.NoShift, smallDy, smallScore, _contentH);
        }

        if (Math.Abs(dy) < minShift)
        {
            // 小位移但分数高 → 画面变了却对不上，按失败处理（不贴帧）。
            return new StitchResult(StitchStatus.Failed, dy, score, _contentH);
        }

        // 铁律 3：score 超阈 → 对不上，不贴帧，也不更新 _lastGoodFrame。
        if (score > _options.ScoreThreshold)
        {
            return new StitchResult(StitchStatus.Failed, dy, score, _contentH);
        }

        // 上限保护：先算出贴完会有多高，再决定贴不贴。
        var newTop = _offset + dy;
        var wouldBeH = Math.Max(_contentH, newTop + h);
        if (wouldBeH > MaxCanvasHeight)
        {
            return new StitchResult(StitchStatus.HeightLimit, dy, score, _contentH);
        }

        // 贴帧。
        if (dy > 0)
        {
            if (newTop + h > _contentH)
            {
                // 只有 [_contentH, newTop+h) 这段是新增内容。
                var copyStartRow = Math.Max(0, _contentH - newTop);
                var rows = h - copyStartRow;
                if (rows > 0)
                {
                    EnsureCapacity(newTop + h);
                    Buffer.BlockCopy(frame.ToArray(), copyStartRow * _w * 4,
                        _canvas, _contentH * _w * 4, rows * _w * 4);
                    _contentH = newTop + h;
                }
            }
            _offset = newTop;
        }
        else if (dy < 0)
        {
            // 铁律 2：往回滚只移动视图，绝不缩短 _contentH，也不改像素。
            _offset = Math.Max(0, _offset + dy);
        }

        _lastGoodFrame = frame.ToArray();
        return new StitchResult(StitchStatus.Ok, dy, score, _contentH);
    }

    /// <summary>
    /// 生成最终位图（已 Freeze）。内容高度为 0 时抛异常 —— 没有内容就没有图。
    /// </summary>
    public BitmapSource ToBitmap()
    {
        if (_contentH <= 0)
            throw new InvalidOperationException("还没有任何内容，无法生成位图");

        var bmp = new WriteableBitmap(_w, _contentH, 96, 96, PixelFormats.Bgra32, null);
        bmp.WritePixels(new Int32Rect(0, 0, _w, _contentH), _canvas, _w * 4, 0);
        bmp.Freeze();
        return bmp;
    }

    // ── 位移搜索 ──

    /// <summary>
    /// 两级 SAD 搜索：粗搜（8×8 降采样）→ 精修（原分辨率 ±8px）。
    /// 只取中间 80% 列。返回 (dy, score)，dy > 0 表示内容下移。
    /// </summary>
    private (int Dy, double Score) FindShift(
        byte[] prev, byte[] cur, int minShift, int maxShift)
    {
        var h = _frameH;
        var ds = Math.Max(1, _options.CoarseDownsample);

        // 中间 80% 列。
        var left = (int)(_w * 0.1);
        var right = _w - left;
        if (right <= left) { left = 0; right = _w; }

        // 粗搜：把两帧降到 w/ds × h/ds 的灰度块。
        var cw = Math.Max(1, (right - left) / ds);
        var ch = Math.Max(1, h / ds);
        var prevC = Downsample(prev, left, right, ch, cw, ds);
        var curC = Downsample(cur, left, right, ch, cw, ds);

        var minShift8 = Math.Max(0, minShift / ds);
        var maxShift8 = Math.Max(minShift8 + 1, maxShift / ds);

        var bestDy8 = 0;
        var bestScore8 = double.MaxValue;

        for (var d8 = -maxShift8; d8 <= maxShift8; d8++)
        {
            var score = CoarseSad(prevC, curC, cw, ch, d8);
            if (score < bestScore8) { bestScore8 = score; bestDy8 = d8; }
        }

        // 注意：这里全程用「内部符号 d」，满足 cur[y] ≈ prev[y-d]。
        // 返回前统一取反成规格约定的 dy。粗搜与精修都在内部符号空间里做，避免混淆。
        var coarse = bestDy8 * ds;
        var radius = _options.FineSearchRadius;
        var lo = coarse - radius;
        var hi = coarse + radius;

        // 限制在可识别区间内（内部符号下绝对值不超过 maxShift，且不小于 minShift）。
        lo = Math.Max(lo, -maxShift);
        hi = Math.Min(hi, maxShift);

        var bestDy = coarse;
        var bestScore = bestScore8;

        for (var d = lo; d <= hi; d++)
        {
            if (Math.Abs(d) < minShift) continue;   // 铁律 1：minShift 以内不参与
            var score = FineSad(prev, cur, left, right, h, d);
            if (score < bestScore) { bestScore = score; bestDy = d; }
        }

        // 符号约定：本方法里的 d 满足 cur[y] ≈ prev[y-d]。
        // 用户向下滚 → 新帧向上移动 → cur[y] ≈ prev[y+dy]，所以这里要把 d 取反，
        // 让返回值的 dy > 0 表示「向下滚动、内容下移」，与规格 §8.2 一致。
        return (-bestDy, bestScore);
    }

    /// <summary>把 [left,right) 列、按 ds×ds 块平均成 cw × ch 的灰度图。</summary>
    private byte[] Downsample(byte[] frame, int left, int right, int ch, int cw, int ds)
    {
        var h = _frameH;
        var outBuf = new byte[cw * ch];

        for (var cy = 0; cy < ch; cy++)
        {
            for (var cx = 0; cx < cw; cx++)
            {
                long sum = 0;
                var n = 0;
                var x0 = left + cx * ds;
                var y0 = cy * ds;

                for (var yy = y0; yy < Math.Min(y0 + ds, h); yy++)
                {
                    for (var xx = x0; xx < Math.Min(x0 + ds, right); xx++)
                    {
                        var i = (yy * _w + xx) * 4;
                        var b = frame[i];
                        var g = frame[i + 1];
                        var r = frame[i + 2];
                        sum += 299 * r + 587 * g + 114 * b;
                        n++;
                    }
                }

                outBuf[cy * cw + cx] = n > 0 ? (byte)(sum / (1000L * n)) : (byte)0;
            }
        }

        return outBuf;
    }

    /// <summary>粗搜的 SAD：按重叠行数归一化，平局偏向 d=0。</summary>
    private static double CoarseSad(byte[] prev, byte[] cur, int cw, int ch, int d)
    {
        var yStart = Math.Max(0, d);
        var yEnd = Math.Min(ch, ch + d);
        var count = yEnd - yStart;
        if (count <= 0) return double.MaxValue;

        long sad = 0;
        for (var y = yStart; y < yEnd; y++)
        {
            var rowPrev = (y - d) * cw;
            var rowCur = y * cw;
            for (var x = 0; x < cw; x++)
            {
                sad += Math.Abs((int)cur[rowCur + x] - prev[rowPrev + x]);
            }
        }

        // 归一化到 0..1：SAD / (像素数 × 255)。
        return sad / (double)(count * cw * 255);
    }

    /// <summary>精修的 SAD：原分辨率、只用中间 80% 列、按重叠像素归一化。</summary>
    private double FineSad(byte[] prev, byte[] cur, int left, int right, int h, int d)
    {
        var yStart = Math.Max(0, d);
        var yEnd = Math.Min(h, h + d);
        var count = yEnd - yStart;
        if (count <= 0) return double.MaxValue;

        var cols = right - left;
        long sad = 0;

        for (var y = yStart; y < yEnd; y++)
        {
            var rowPrev = (y - d) * _w;
            var rowCur = y * _w;
            for (var x = left; x < right; x++)
            {
                var iPrev = (rowPrev + x) * 4;
                var iCur = (rowCur + x) * 4;
                // 灰度差用绿色通道近似（屏幕内容的绿色分量最接近亮度，且省两次乘加）。
                // 说明：这里追求速度；精确灰度在 BandProbe 里做，拼接只需要相对大小。
                sad += Math.Abs((int)cur[iCur + 1] - prev[iPrev + 1]);
            }
        }

        return sad / (double)(count * cols * 255);
    }

    /// <summary>
    /// 只在 |d| &lt; <paramref name="minShift"/> 的小位移区间里搜索，返回真实位移与分数。
    /// 主搜索把这一段排除了（防止 dy=0 变成伪最优解），但判「到底」时需要这段的真实数据。
    /// 区间内无任何可比较位移时返回 <c>(-1, MaxValue)</c>（必然不满足 NoShift 的低分条件）。
    /// </summary>
    private (int Dy, double Score) FindSmallShift(
        byte[] prev, byte[] cur, int minShift, int h)
    {
        var left = (int)(_w * 0.1);
        var right = _w - left;
        if (right <= left) { left = 0; right = _w; }

        var limit = Math.Max(1, minShift - 1);
        var bestD = 0;
        var bestScore = double.MaxValue;

        for (var d = -limit; d <= limit; d++)
        {
            var score = FineSad(prev, cur, left, right, h, d);
            if (score < bestScore) { bestScore = score; bestD = d; }
        }

        if (bestScore == double.MaxValue) return (-1, double.MaxValue);

        // 与主搜索同一套符号约定：内部 d 要取反才是内容位移。
        return (-bestD, bestScore);
    }

    /// <summary>确保 canvas 至少能容纳 <paramref name="rows"/> 行，按需翻倍扩容。</summary>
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

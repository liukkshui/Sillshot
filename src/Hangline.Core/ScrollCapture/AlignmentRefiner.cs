namespace Hangline.Core.ScrollCapture;

/// <summary>
/// 一次对齐细化的结果。
/// <see cref="Dy"/> 用 <b>严格</b>符号约定：<c>dy &gt; 0</c> 表示新帧内容相对上一帧向上移动了 dy 行，
/// 即 <c>prev[y] == cur[y - dy]</c>。这与 <see cref="Stitcher"/> 返回值里的 dy 同号
/// （Stitcher 内部还多一层「新帧顶端在画布上的位移」的符号，不要混用）。
/// </summary>
public readonly record struct AlignedOffset(int Dy, double Error);

/// <summary>
/// 子行级对齐细化（v0.4.1 / Task S Phase A）。
///
/// 存在的理由：行哈希是 8 归并的**分段均值**，两行差 1~2px 时哈希仍可能相等，
/// 于是粗定位给出的 dy 会偏 1~2 行。拼到上千行后就是肉眼可见的错位线。
/// 这里用只算绿通道的抽样 SAD 在粗定位附近找真正误差最小的整数位移。
///
/// 刻意做成**纯函数**：不依赖 <see cref="Stitcher"/> 的任何状态，
/// 这样既能被主通道调用，也能被惯性先验、块级估计器等新通道复用。
/// </summary>
public static class AlignmentRefiner
{
    /// <summary>沿 x 每多少像素取一个采样点。</summary>
    private const int ColumnStep = 8;

    /// <summary>采样点少于这个数就认为该候选不可靠，直接跳过（小图/极端位移时会触发）。</summary>
    private const int MinSamples = 16;

    /// <summary>最小平均误差超过这个值就认为「没找到」，退回粗定位（宁可不动，也不瞎挪）。</summary>
    private const double MaxAcceptableError = 12.0;

    /// <summary>
    /// 在 <paramref name="guessDy"/> 附近 ±<paramref name="searchRows"/> 行内，
    /// 用只算绿通道的抽样 SAD 找误差最小的整数位移。
    /// </summary>
    /// <param name="prev">上一帧 BGRA。</param>
    /// <param name="cur">新帧 BGRA。</param>
    /// <param name="width">帧宽。</param>
    /// <param name="ignoreRightPixels">右侧排除的列数（滚动条）。</param>
    /// <param name="guessDy">粗定位的位移（&gt;0 表示内容向上移、新帧更靠下）。</param>
    /// <param name="searchRows">搜索半径（默认 3）。</param>
    /// <param name="rowStep">抽样行步长（默认 4，越小越准越慢）。</param>
    public static AlignedOffset Refine(
        ReadOnlySpan<byte> prev, ReadOnlySpan<byte> cur, int width,
        int ignoreRightPixels, int guessDy, int searchRows = 3, int rowStep = 4)
    {
        var stride = width * 4;
        if (stride <= 0) return new AlignedOffset(guessDy, double.MaxValue);

        var prevH = prev.Length / stride;
        var curH = cur.Length / stride;
        var h = Math.Min(prevH, curH);
        if (h <= 0) return new AlignedOffset(guessDy, double.MaxValue);

        var usableWidth = ignoreRightPixels > 0 && width > ignoreRightPixels
            ? width - ignoreRightPixels
            : width;
        if (usableWidth <= 0) return new AlignedOffset(guessDy, double.MaxValue);

        if (rowStep < 1) rowStep = 1;
        var radius = Math.Max(0, searchRows);

        var lower = guessDy - radius;
        var upper = guessDy + radius;

        var bestDy = guessDy;
        var bestError = double.MaxValue;
        var found = false;

        for (var d = lower; d <= upper; d++)
        {
            // 候选位移超出帧范围时根本没有重叠，跳过（不是「误差最大」而是「不可评估」）。
            if (d > 0 && d >= h) continue;
            if (d < 0 && -d >= h) continue;

            long totalDiff = 0;
            long samples = 0;

            // 只遍历 valid 区：y >= max(0, d)，且 y-d 必须落在 cur 内（否则会读出界）。
            var yStart = Math.Max(0, d);
            var yEnd = Math.Min(h, curH + d);
            for (var y = yStart; y < yEnd; y += rowStep)
            {
                var rowPrev = y * stride;
                var rowCur = (y - d) * stride;

                for (var x = 0; x < usableWidth; x += ColumnStep)
                {
                    // BGRA 布局：+1 是绿通道，近似亮度，最省又够判别。
                    totalDiff += Math.Abs(prev[rowPrev + x * 4 + 1] - cur[rowCur + x * 4 + 1]);
                    samples++;
                }
            }

            if (samples < MinSamples) continue;   // 采样太少 → 该候选不可信

            var error = totalDiff / (double)samples;
            if (error < bestError)
            {
                bestError = error;
                bestDy = d;
                found = true;
            }
        }

        if (!found) return new AlignedOffset(guessDy, double.MaxValue);

        // 最小的误差仍然很大（比如内容是彻底换了）→ 宁可不动，也不要为了「找到最小」而挪到错位置。
        if (bestError > MaxAcceptableError) return new AlignedOffset(guessDy, bestError);

        return new AlignedOffset(bestDy, bestError);
    }
}

namespace Sillshot.Core.ScrollCapture;

/// <summary>
/// 横带采样与 1D 互相关（v0.4.0）。
///
/// 用途：自动滚动时判断「画面还在动没」。抓整帧来判太贵，只抓一条横带、
/// 对它的**行灰度投影**做 1D 互相关，成本可忽略（微秒级）。
///
/// 为什么用投影而不是原图：垂直滚动时整行同步平移，行投影已足够定出 dy，
/// 且对单行内的噪声天然不敏感。
/// </summary>
public static class BandProbe
{
    /// <summary>
    /// 对横带每一行求 BT.601 灰度均值，写入 <paramref name="outProfile"/>
    /// （长度必须等于 <paramref name="bandHeight"/>）。
    /// </summary>
    public static void GrayProfile(
        ReadOnlySpan<byte> bgra, int w, int h, int bandTop, int bandHeight, Span<byte> outProfile)
    {
        if (w <= 0 || h <= 0)
            throw new ArgumentOutOfRangeException(nameof(w), $"帧尺寸无效：{w}x{h}");
        if (bandTop < 0 || bandHeight <= 0 || bandTop + bandHeight > h)
            throw new ArgumentOutOfRangeException(nameof(bandTop),
                $"横带 {bandTop}+{bandHeight} 超出帧高 {h}");
        if (bgra.Length < w * h * 4)
            throw new ArgumentOutOfRangeException(nameof(bgra),
                $"像素缓冲长度 {bgra.Length} 小于 {w}x{h}x4");
        if (outProfile.Length < bandHeight)
            throw new ArgumentOutOfRangeException(nameof(outProfile),
                $"目标 profile 长度 {outProfile.Length} 装不下横带高度 {bandHeight}");

        for (var row = 0; row < bandHeight; row++)
        {
            var y = bandTop + row;
            var baseIdx = y * w * 4;
            long sum = 0;

            for (var x = 0; x < w; x++)
            {
                var i = baseIdx + x * 4;
                // BGRA 顺序：i+2=R, i+1=G, i=B。
                var b = bgra[i];
                var g = bgra[i + 1];
                var r = bgra[i + 2];
                // BT.601：0.299R + 0.587G + 0.114B，整数化避免浮点误差。
                sum += 299 * r + 587 * g + 114 * b;
            }

            // 除以 (1000 * w) 得到 0..255 的均值。
            outProfile[row] = (byte)(sum / (1000L * w));
        }
    }

    /// <summary>
    /// 两条 profile 做 SAD 全搜索，返回位移 d（单位：行）。
    ///
    /// **方向约定**：返回的 d 满足 <c>cur[y] ≈ prev[y - d]</c>。
    /// - 内容整体下移（用户往回滚，看到更早的内容）→ d 为正；
    /// - 内容上移（用户向下滚，看到更新的内容）→ d 为负。
    ///
    /// 搜索区间为 <c>[-maxShift, maxShift]</c>；两侧都只比较**重叠部分**，
    /// 并对参与比较的行数归一化，避免「位移越大、比较的行越少、SAD 反而更小」的偏置。
    /// 平局（比如一片纯色，任何位移 SAD 都是 0）一律选 0，即「没动」。
    /// </summary>
    public static int Correlate(ReadOnlySpan<byte> prev, ReadOnlySpan<byte> cur, int maxShift)
    {
        if (prev.Length == 0 || cur.Length == 0)
            throw new ArgumentException("profile 不能为空");
        if (maxShift < 0)
            throw new ArgumentOutOfRangeException(nameof(maxShift), $"maxShift 不能为负：{maxShift}");
        if (prev.Length != cur.Length)
            throw new ArgumentException($"两条 profile 长度必须相同：{prev.Length} vs {cur.Length}");

        var n = prev.Length;
        var limit = Math.Min(maxShift, n - 1);
        if (limit <= 0) return 0;

        var bestD = 0;
        var bestScore = double.MaxValue;

        for (var d = -limit; d <= limit; d++)
        {
            // cur[y] 对 prev[y-d]；只比较两边都存在的行。
            var yStart = Math.Max(0, d);
            var yEnd = Math.Min(n, n + d);
            var count = yEnd - yStart;
            if (count <= 0) continue;

            long sad = 0;
            for (var y = yStart; y < yEnd; y++)
            {
                sad += Math.Abs((int)cur[y] - prev[y - d]);
            }

            var score = sad / (double)count;

            // 严格小于才更新：d 从负到正扫描，平局时保留更靠近 0 的解。
            // 但若当前最优是远离 0 的，而这一轮 0 也能打平，我们希望选 0 ——
            // 用「相等且更靠近 0」作为次级判据。
            if (score < bestScore || (score == bestScore && Math.Abs(d) < Math.Abs(bestD)))
            {
                bestScore = score;
                bestD = d;
            }
        }

        return bestD;
    }
}

namespace Sillshot.Core.ScrollCapture;

/// <summary>
/// 行哈希（v0.4.0，算法参考 jietuba 的 longstitch/hash.rs）。
///
/// 核心思路：把「二维像素匹配」降成「一维序列匹配」——
/// 每一行算一个 64 位指纹，之后找重叠区域只需在两条指纹序列里做 LCS，
/// 比逐像素 SAD 快得多，而且天然容忍单行内的细微噪声。
///
/// 两种指纹，用途不同：
/// - <see cref="RowToneHash"/>：整行 RGB 均值（每通道按 8 归并）→ 很稳，用来判「大致同一行」。
/// - <see cref="RowFingerprint"/>：逐像素可逆混合 → 只有像素完全相同的两行才相等，
///   用来区分「墨点一样多但位置不同」的两行。
/// </summary>
public static class RowHash
{
    /// <summary>均值归并到 8 的倍数：抵消抓帧时 ±几级的随机噪声，是本方案抗噪的关键一步。</summary>
    private const int ToneQuantum = 8;

    /// <summary>逐像素指纹用的混合常数（斐波那契哈希），保证「只差一个字」的两行不会撞。</summary>
    private const ulong FingerprintMix = 0x517c_c1b7_2722_0a95UL;

    /// <summary>
    /// 计算一行整行的 RGB 均值哈希（每通道按 <see cref="ToneQuantum"/> 归并）。
    /// </summary>
    /// <param name="rowBgra">该行的 BGRA 字节（长度 = 宽度 × 4）。</param>
    /// <param name="effectiveWidthPx">参与计算的像素数（右侧滚动条要排除时比总宽小）。</param>
    public static ulong RowToneHash(ReadOnlySpan<byte> rowBgra, int effectiveWidthPx)
    {
        if (effectiveWidthPx <= 0) return 0;

        long bSum = 0, gSum = 0, rSum = 0;
        var n = Math.Min(effectiveWidthPx, rowBgra.Length / 4);

        for (var x = 0; x < n; x++)
        {
            var i = x * 4;
            bSum += rowBgra[i];
            gSum += rowBgra[i + 1];
            rSum += rowBgra[i + 2];
        }

        if (n <= 0) return 0;

        var r = (ulong)((rSum / n / ToneQuantum) * ToneQuantum);
        var g = (ulong)((gSum / n / ToneQuantum) * ToneQuantum);
        var b = (ulong)((bSum / n / ToneQuantum) * ToneQuantum);

        // 三个质数分别乘加，让不同通道的组合尽量散开（同 jietuba 的系数）。
        return r * 73856093UL + g * 19349663UL + b * 83492791UL;
    }

    /// <summary>
    /// 计算一行的**分段均值哈希**：把整行切成 32 段，每段求 RGB 均值（每通道按 8 归并），
    /// 再把 32 个分量的哈希混成一个 64 位值。
    ///
    /// 为什么不用「整行单一均值」：那只剩 32 个灰度档，长图拼到上千行必然碰撞。
    /// 分段后等效维度是 32×3，碰撞概率大幅下降，同时仍保留抗噪性
    /// （重绘导致的 ±几级像素差会被 8 归并吃掉）。
    /// </summary>
    public static ulong RowSegmentHash(ReadOnlySpan<byte> rowBgra, int effectiveWidthPx)
    {
        const int Segments = 32;
        var n = Math.Min(effectiveWidthPx, rowBgra.Length / 4);
        if (n <= 0) return 0;

        var h = 0UL;
        for (var seg = 0; seg < Segments; seg++)
        {
            var start = n * seg / Segments;
            var end = Math.Max(start + 1, n * (seg + 1) / Segments);
            if (end > n) end = n;

            long bSum = 0, gSum = 0, rSum = 0;
            for (var x = start; x < end; x++)
            {
                var i = x * 4;
                bSum += rowBgra[i];
                gSum += rowBgra[i + 1];
                rSum += rowBgra[i + 2];
            }

            var count = Math.Max(1, end - start);
            var r = (ulong)((rSum / count / ToneQuantum) * ToneQuantum);
            var g = (ulong)((gSum / count / ToneQuantum) * ToneQuantum);
            var b = (ulong)((bSum / count / ToneQuantum) * ToneQuantum);

            var segHash = r * 73856093UL + g * 19349663UL + b * 83492791UL;
            // 把每段的哈希旋转后混进总哈希：位置信息也参与区分。
            h ^= (segHash << (seg % 53)) | (segHash >> (64 - seg % 53));
            h *= FingerprintMix;
        }

        return h;
    }

    /// <summary>
    /// 计算一行的逐像素指纹：8 字节一个字，`rotate_left(5) ^ word` 再混一个常数。
    ///
    /// 每一步都可逆，所以「只差一个字节」的两行必然得到不同指纹——
    /// 精确但要**求像素完全一致**，真实界面的重绘差异会让它失效，所以只用作备用通道。
    /// </summary>
    public static ulong RowFingerprint(ReadOnlySpan<byte> rowBgra, int effectiveWidthPx)
    {
        var bytesToRead = Math.Min(effectiveWidthPx * 4, rowBgra.Length);
        if (bytesToRead <= 0) return 0;

        var span = rowBgra[..bytesToRead];
        var h = 0UL;

        var wordCount = span.Length / 8;
        for (var w = 0; w < wordCount; w++)
        {
            var word = ToUInt64(span.Slice(w * 8, 8));
            h = (h << 5 | h >> 59) ^ word;     // rotate_left(5)
            h *= FingerprintMix;
        }

        for (var i = wordCount * 8; i < span.Length; i++)
        {
            h = (h << 5 | h >> 59) ^ span[i];
            h *= FingerprintMix;
        }

        return h;
    }

    /// <summary>
    /// 逐行计算整幅图的色调哈希。行序 top-down（与 FrameGrabber 的 DIB 布局一致）。
    /// </summary>
    /// <param name="bgra">整幅 BGRA 缓冲。</param>
    /// <param name="width">图宽（像素）。</param>
    /// <param name="yStart">起始行（含）。</param>
    /// <param name="yEnd">结束行（不含）。</param>
    /// <param name="ignoreRightPixels">右侧要排除的列数（滚动条）；0 表示不排除。</param>
    public static ulong[] ComputeRowToneHashes(
        ReadOnlySpan<byte> bgra, int width, int yStart, int yEnd, int ignoreRightPixels)
    {
        var effectiveWidth = EffectiveWidth(width, ignoreRightPixels);
        var stride = width * 4;

        var height = stride > 0 ? bgra.Length / stride : 0;
        yStart = Math.Clamp(yStart, 0, height);
        yEnd = Math.Clamp(yEnd, yStart, height);

        var result = new ulong[yEnd - yStart];
        for (var y = yStart; y < yEnd; y++)
        {
            var row = bgra.Slice(y * stride, stride);
            result[y - yStart] = RowToneHash(row, effectiveWidth);
        }
        return result;
    }

    /// <summary>逐行计算整幅图的分段均值哈希（抗噪，拼接主通道）。</summary>
    public static ulong[] ComputeRowSegmentHashes(
        ReadOnlySpan<byte> bgra, int width, int yStart, int yEnd, int ignoreRightPixels)
    {
        var effectiveWidth = EffectiveWidth(width, ignoreRightPixels);
        var stride = width * 4;

        var height = stride > 0 ? bgra.Length / stride : 0;
        yStart = Math.Clamp(yStart, 0, height);
        yEnd = Math.Clamp(yEnd, yStart, height);

        var result = new ulong[yEnd - yStart];
        for (var y = yStart; y < yEnd; y++)
        {
            var row = bgra.Slice(y * stride, stride);
            result[y - yStart] = RowSegmentHash(row, effectiveWidth);
        }
        return result;
    }

    /// <summary>逐行计算整幅图的逐像素指纹。</summary>
    public static ulong[] ComputeRowFingerprints(
        ReadOnlySpan<byte> bgra, int width, int yStart, int yEnd, int ignoreRightPixels)
    {
        var effectiveWidth = EffectiveWidth(width, ignoreRightPixels);
        var stride = width * 4;

        var height = stride > 0 ? bgra.Length / stride : 0;
        yStart = Math.Clamp(yStart, 0, height);
        yEnd = Math.Clamp(yEnd, yStart, height);

        var result = new ulong[yEnd - yStart];
        for (var y = yStart; y < yEnd; y++)
        {
            var row = bgra.Slice(y * stride, stride);
            result[y - yStart] = RowFingerprint(row, effectiveWidth);
        }
        return result;
    }

    private static int EffectiveWidth(int width, int ignoreRightPixels)
        => ignoreRightPixels > 0 && width > ignoreRightPixels
            ? width - ignoreRightPixels
            : width;

    private static ulong ToUInt64(ReadOnlySpan<byte> b)
        => (ulong)b[0] | (ulong)b[1] << 8 | (ulong)b[2] << 16 | (ulong)b[3] << 24
         | (ulong)b[4] << 32 | (ulong)b[5] << 40 | (ulong)b[6] << 48 | (ulong)b[7] << 56;
}

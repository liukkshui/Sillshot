namespace Sillshot.Core.ScrollCapture;

/// <summary>一个重叠候选：seq1 起点、seq2 起点、重叠行数。</summary>
public readonly record struct OverlapRun(int Start1, int Start2, int Length);

/// <summary>
/// LCS（最长公共子串）匹配（v0.4.0，算法参考 jietuba 的 longstitch/lcs.rs）。
///
/// 输入是两条**行哈希序列**，找它们最长的公共连续段 = 两帧的重叠区域。
/// 用滚动数组做 DP，内存 O(n)；同时提供「多候选」版本供上层纠错。
/// </summary>
public static class RowSequenceMatch
{
    /// <summary>
    /// 找最长公共连续段。返回 (-1, -1, 0) 表示没有达到阈值。
    /// </summary>
    /// <param name="seq1">图 1 的行哈希。</param>
    /// <param name="seq2">图 2 的行哈希。</param>
    /// <param name="minRatio">最小匹配长度占较短序列的比例（jietuba 默认 0.01）。</param>
    public static OverlapRun FindLongestCommonRun(
        IReadOnlyList<ulong> seq1, IReadOnlyList<ulong> seq2, double minRatio)
    {
        var m = seq1.Count;
        var n = seq2.Count;
        if (m == 0 || n == 0) return new OverlapRun(-1, -1, 0);

        var minLength = Math.Max(1, (int)(Math.Min(m, n) * minRatio));

        var prev = new int[n + 1];
        var curr = new int[n + 1];
        var best = 0;
        var endI = 0;
        var endJ = 0;

        for (var i = 1; i <= m; i++)
        {
            Array.Clear(curr, 0, curr.Length);

            for (var j = 1; j <= n; j++)
            {
                if (seq1[i - 1] == seq2[j - 1])
                {
                    curr[j] = prev[j - 1] + 1;
                    if (curr[j] > best)
                    {
                        best = curr[j];
                        endI = i;
                        endJ = j;
                    }
                }
            }

            var tmp = prev;
            prev = curr;
            curr = tmp;
        }

        if (best < minLength) return new OverlapRun(-1, -1, 0);

        return new OverlapRun(endI - best, endJ - best, best);
    }

    /// <summary>
    /// 找前 <paramref name="topK"/> 个**不重叠**的公共段候选，按长度降序。
    ///
    /// 为什么要多候选：最长的那段未必是对的（页面里可能有两块长得一样的内容）。
    /// 上层用「贴完不能让图变短」这类规则从候选里挑，比只取最长稳得多。
    /// </summary>
    public static IReadOnlyList<OverlapRun> FindTopCommonRuns(
        IReadOnlyList<ulong> seq1, IReadOnlyList<ulong> seq2, double minRatio, int topK)
    {
        var m = seq1.Count;
        var n = seq2.Count;
        if (m == 0 || n == 0 || topK <= 0) return Array.Empty<OverlapRun>();

        var minLength = Math.Max(1, (int)(Math.Min(m, n) * minRatio));

        // 只从两边都出现过的哈希值出发（否则不可能构成匹配）。
        var inSeq2 = new HashSet<ulong>(seq2);
        var candidates = new List<OverlapRun>();

        for (var i = 0; i < m; i++)
        {
            if (!inSeq2.Contains(seq1[i])) continue;

            for (var j = 0; j < n; j++)
            {
                if (seq1[i] != seq2[j]) continue;

                // 只从「段开头」扩展：若前一个哈希也相同，说明 i/j 只是更长段的后缀，
                // 跳过它可以大幅减少重复候选（jietuba 的 maximal_only）。
                if (i > 0 && j > 0 && seq1[i - 1] == seq2[j - 1]) continue;

                var len = 0;
                while (i + len < m && j + len < n && seq1[i + len] == seq2[j + len]) len++;

                if (len >= minLength)
                {
                    candidates.Add(new OverlapRun(i, j, len));
                }
            }
        }

        if (candidates.Count == 0) return Array.Empty<OverlapRun>();

        // 长度降序；长度相同优先更靠后的 start1（正常向下滚动时重叠就在末尾）。
        candidates.Sort((a, b) =>
        {
            var c = b.Length.CompareTo(a.Length);
            if (c != 0) return c;
            c = b.Start1.CompareTo(a.Start1);
            if (c != 0) return c;
            return a.Start2.CompareTo(b.Start2);
        });

        // 选前 K 个互不显著重叠的候选。
        var selected = new List<OverlapRun>();
        foreach (var cand in candidates)
        {
            var candEnd = cand.Start1 + cand.Length;
            var overlapsExisting = false;

            foreach (var used in selected)
            {
                var usedEnd = used.Start1 + used.Length;
                var overlapStart = Math.Max(used.Start1, cand.Start1);
                var overlapEnd = Math.Min(usedEnd, candEnd);
                if (overlapEnd > overlapStart && overlapEnd - overlapStart > cand.Length / 2)
                {
                    overlapsExisting = true;
                    break;
                }
            }

            if (overlapsExisting) continue;

            selected.Add(cand);
            if (selected.Count >= topK) break;
        }

        return selected;
    }
}

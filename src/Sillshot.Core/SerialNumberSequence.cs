namespace Sillshot.Core;

/// <summary>已放置序号的分配规则（v0.4.1，纯逻辑可单测）。</summary>
public static class SerialNumberSequence
{
    /// <summary>
    /// 下一个序号 = 现存序号最大值 + 1；空列表为 1。
    /// **不**维护跨调用的计数器：撤销掉的号会被重新使用，这样连点 1/2/3 撤销两次再点是 2，
    /// 连续、不重号、也没有空洞。撤销的若不是序号（栈仍 [1,2,3]）自然得 4。见 Ruling R5b。
    ///
    /// 非正数（0 与负数）视作"不存在的号"直接忽略：徽章编号永远从 1 开始，
    /// 若把它们算进 max，一个误构造的 0 号就会把结果拖成 0（再被钳回 1），语义混乱。
    /// </summary>
    public static long Next(IReadOnlyList<long> appliedNumbers)
    {
        var max = 0L;
        for (var i = 0; i < appliedNumbers.Count; i++)
        {
            var n = appliedNumbers[i];
            if (n > max) max = n;
        }
        return Math.Max(1, max + 1);
    }
}

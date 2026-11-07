using Hangline.Core;
using Xunit;

/// <summary>
/// 序号分配规则的纯逻辑（v0.4.1）。
///
/// 规则（Ruling R5b）：下一个序号 = 现存序号最大值 + 1，空列表为 1。
/// **不**维护跨调用计数器——撤销掉的号会被重新使用，这样连点 1/2/3 撤销两次再点是 2，
/// 连续、不重号、也没有空洞。撤销的若不是序号（栈仍 [1,2,3]）自然得 4。
/// </summary>
public class SerialNumberSequenceTests
{
    [Fact]
    public void EmptyListReturnsOne()
    {
        Assert.Equal(1, SerialNumberSequence.Next(Array.Empty<long>()));
    }

    [Fact]
    public void AfterUndoingTwoOfThreeReturnsTwo()
    {
        // 连点 1/2/3 后撤销两次，栈内只剩 [1]；下一步应该是 2（而不是 4）。
        Assert.Equal(2, SerialNumberSequence.Next(new[] { 1L }));
    }

    [Fact]
    public void NeverRepeatsAnExistingNumber()
    {
        // 乱序也取对：max 是 5，所以下一个是 6。
        Assert.Equal(6, SerialNumberSequence.Next(new[] { 1L, 5L, 3L }));
    }
}

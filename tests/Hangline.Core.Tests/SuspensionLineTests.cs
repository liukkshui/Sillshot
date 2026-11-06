using Hangline.Core.Physics;
using Xunit;

public class SuspensionLineTests
{
    [Fact]
    public void CenterSagsMost()
    {
        // 1000 宽的绳，中段下垂量最大，两端为 0。
        var max = SuspensionLine.MaxSag(1000, weight: 5, baseSag: 8, capacity: 100);
        var yMid = SuspensionLine.SagAt(500, max, 1000, 500);
        var yEdge = SuspensionLine.SagAt(500, max, 1000, 0);
        Assert.True(yMid > yEdge);
        Assert.Equal(0, yEdge, 3);
    }

    [Fact]
    public void MoreWeightSagsMore()
    {
        var light = SuspensionLine.MaxSag(1000, weight: 1, baseSag: 8, capacity: 100);
        var heavy = SuspensionLine.MaxSag(1000, weight: 20, baseSag: 8, capacity: 100);
        Assert.True(heavy > light, "挂得多应该更坠");
    }

    [Fact]
    public void ZeroWeightUsesBaseSag()
    {
        // 一条空绳（weight=0）仍有底座下垂（自重），用 baseSag*1。
        var s = SuspensionLine.MaxSag(1000, weight: 0, baseSag: 8, capacity: 100);
        Assert.Equal(8, s, 3);
    }

    [Fact]
    public void WideLineSagScalesWithWidth()
    {
        // 同样重量，更宽的绳下垂更多（跨度大）。
        var narrow = SuspensionLine.MaxSag(500, weight: 10, baseSag: 8, capacity: 100);
        var wide = SuspensionLine.MaxSag(2000, weight: 10, baseSag: 8, capacity: 100);
        Assert.True(wide > narrow);
    }
}
using System.Windows;
using Hangline.Core;
using Xunit;

public class SelectionMathTests
{
    [Fact]
    public void NormalizesReverseDrag()
    {
        var r = SelectionMath.Normalize(100, 80, 20, 30);
        Assert.Equal(new Int32Rect(20, 30, 80, 50), r);
    }

    [Fact]
    public void ClampsToBounds()
    {
        var r = SelectionMath.Clamp(new Int32Rect(-10, -10, 100, 100), 1920, 1080);
        Assert.Equal(new Int32Rect(0, 0, 90, 90), r);
    }

    [Fact]
    public void SquaresUsingShorterSide()
    {
        var r = SelectionMath.Square(new Int32Rect(0, 0, 200, 100));
        Assert.Equal(100, r.Width);
        Assert.Equal(100, r.Height);
    }

    [Fact]
    public void RejectsTinySelection()
    {
        Assert.False(SelectionMath.IsUsable(new Int32Rect(0, 0, 3, 3)));
        Assert.True(SelectionMath.IsUsable(new Int32Rect(0, 0, 4, 4)));
    }
}

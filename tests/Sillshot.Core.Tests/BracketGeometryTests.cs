using Sillshot.Core;
using Xunit;

/// <summary>
/// 括号包注几何（v0.4.1 Task 8）。
///
/// 语义：把一段内容「括起来」。竖直版在矩形的**左右两侧**各画一个向内的「⌐」，
/// 水平版在**上下两侧**各画一个向内的「⌐」。
///
/// 纯逻辑、不碰 WPF，所以能在 Core 里单测；编辑器 UI 层拿到点序列后只负责连线。
/// </summary>
public class BracketGeometryTests
{
    // ---------- 竖直括注 ----------

    [Fact]
    public void VerticalHasFourPointsPerSide()
    {
        var b = BracketGeometry.Vertical(0, 0, 200, 100, 0.15);
        Assert.Equal(4, b.Left.Count);
        Assert.Equal(4, b.Right.Count);
    }

    [Fact]
    public void VerticalArmsPointInward()
    {
        // 左括号：第一个点的 X 必须比第二个点大（先从右边起笔，再折到左边缘），
        // 这样臂才朝内容方向伸，而不是朝画布外面。
        var b = BracketGeometry.Vertical(0, 0, 200, 100, 0.15);
        Assert.True(b.Left[0].X > b.Left[1].X,
            $"左括号首点 X={b.Left[0].X} 应大于次点 X={b.Left[1].X}");

        // 右括号相反：首点从左边（内容方向）起笔，折到右边缘。
        Assert.True(b.Right[0].X < b.Right[1].X,
            $"右括号首点 X={b.Right[0].X} 应小于次点 X={b.Right[1].X}");
    }

    [Fact]
    public void VerticalRealCoordinatesMatchTheFormula()
    {
        // 这是报告里要贴「真实点坐标」的那一条：把公式钉死，防止以后悄悄改算法。
        // w=200, armRatio=0.15 → arm = 30（0.15×200，未被 clamp 改动）。
        var b = BracketGeometry.Vertical(0, 0, 200, 100, 0.15);
        Assert.Equal(30, b.ArmLength, 6);

        // 左：(x+arm,y) → (x,y) → (x,y+h) → (x+arm,y+h)
        AssertPoint(b.Left[0], 30, 0);
        AssertPoint(b.Left[1], 0, 0);
        AssertPoint(b.Left[2], 0, 100);
        AssertPoint(b.Left[3], 30, 100);

        // 右：(x+w-arm,y) → (x+w,y) → (x+w,y+h) → (x+w-arm,y+h)
        AssertPoint(b.Right[0], 170, 0);
        AssertPoint(b.Right[1], 200, 0);
        AssertPoint(b.Right[2], 200, 100);
        AssertPoint(b.Right[3], 170, 100);
    }

    [Fact]
    public void ArmIsClampedToSafeRange()
    {
        // 极窄矩形：armRatio 取上限 0.4，臂长也不许超过宽度的一半（否则两个臂会交叉）。
        var narrow = BracketGeometry.Vertical(0, 0, 10, 100, 0.4);
        Assert.True(narrow.ArmLength <= 5,
            $"窄矩形臂长 {narrow.ArmLength} 应 <= 宽度一半 5");

        // 下界同理：armRatio 太小会被抬到 5% 宽度，否则括号看起来像没画。
        var tiny = BracketGeometry.Vertical(0, 0, 200, 100, 0.0);
        Assert.Equal(10, tiny.ArmLength, 6);
    }

    // ---------- 水平括注 ----------

    [Fact]
    public void HorizontalSwapsAxes()
    {
        // 水平版括住左右方向的内容，臂长按**高度**算：h=100, 0.15 → 15
        // （如果误按宽度算会得到 30，这条断言就能抓住）。
        var b = BracketGeometry.Horizontal(0, 0, 200, 100, 0.15);
        Assert.Equal(15, b.ArmLength, 6);
        Assert.Equal(4, b.Top.Count);
        Assert.Equal(4, b.Bottom.Count);
    }

    [Fact]
    public void HorizontalArmsPointIntoTheContent()
    {
        // 上括号：首点在内容内侧（y 更大），次点贴顶边。
        var b = BracketGeometry.Horizontal(0, 0, 200, 100, 0.15);
        Assert.True(b.Top[0].Y > b.Top[1].Y,
            $"上括号首点 Y={b.Top[0].Y} 应大于次点 Y={b.Top[1].Y}");
        Assert.True(b.Bottom[0].Y < b.Bottom[1].Y,
            $"下括号首点 Y={b.Bottom[0].Y} 应小于次点 Y={b.Bottom[1].Y}");
    }

    // ---------- 退化输入 ----------

    [Fact]
    public void DegenerateReturnsEmpty()
    {
        var zero = BracketGeometry.Vertical(0, 0, 0, 100);
        Assert.Empty(zero.Left);
        Assert.Empty(zero.Right);

        var negative = BracketGeometry.Vertical(0, 0, 100, -5);
        Assert.Empty(negative.Left);
        Assert.Empty(negative.Right);

        var nan = BracketGeometry.Vertical(0, 0, double.NaN, 100);
        Assert.Empty(nan.Left);
        Assert.Empty(nan.Right);

        var hZero = BracketGeometry.Horizontal(0, 0, 100, 0);
        Assert.Empty(hZero.Top);
        Assert.Empty(hZero.Bottom);
    }

    private static void AssertPoint(Vec2 p, double x, double y)
    {
        Assert.Equal(x, p.X, 6);
        Assert.Equal(y, p.Y, 6);
    }
}

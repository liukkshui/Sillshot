using Hangline.Core;
using Xunit;

/// <summary>「悬停采纳控件」的类型取舍规则（v0.4.1，UIA 嗅探用）。</summary>
public class WindowPickPolicyTests
{
    [Theory]
    [InlineData("ControlType.Window", true)]
    [InlineData("ControlType.Pane", true)]
    [InlineData("ControlType.Document", true)]
    [InlineData("ControlType.Group", true)]
    [InlineData("ControlType.Custom", true)]
    [InlineData("ControlType.Image", true)]
    [InlineData("ControlType.ScrollBar", false)]
    [InlineData("ControlType.TitleBar", false)]
    [InlineData("ControlType.MenuItem", false)]
    [InlineData("ControlType.Separator", false)]
    [InlineData("ControlType.Thumb", false)]     // 滑动条的滑块，太小
    [InlineData("ControlType.ToolTip", false)]   // 纯装饰
    [InlineData("Window", true)]            // 不带前缀也接受
    [InlineData("controltype.Window", true)] // 大小写不敏感
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AdoptableControlTypes(string? name, bool expected)
    {
        Assert.Equal(expected, WindowPickPolicy.IsAdoptableControlType(name));
    }
}

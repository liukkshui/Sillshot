using Hangline.Core;
using Xunit;

public class HotkeyGestureTests
{
    [Theory]
    [InlineData("Ctrl+Alt+S", 0x0002u | 0x0001u, 0x53u)]
    [InlineData("ctrl+alt+s", 0x0002u | 0x0001u, 0x53u)]
    [InlineData("Win+Shift+T", 0x0008u | 0x0004u, 0x54u)]
    [InlineData("F5", 0u, 0x74u)]
    public void ParsesModifiersAndKey(string text, uint mods, uint vk)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var m, out var k));
        Assert.Equal(mods, m);
        Assert.Equal(vk, k);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Nope")]
    [InlineData("Ctrl+Alt")]
    public void RejectsInvalid(string text)
    {
        Assert.False(HotkeyGesture.TryParse(text, out _, out _));
    }

    [Fact]
    public void FormatsRoundTrip()
    {
        Assert.True(HotkeyGesture.TryParse("Ctrl+Alt+S", out var m, out var k));
        Assert.Equal("Ctrl+Alt+S", HotkeyGesture.Format(m, k));
    }
}

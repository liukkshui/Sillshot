using System.Windows.Input;
using Sillshot.Core;
using Xunit;

public class HotkeySnifferTests
{
    [Fact]
    public void ModifiersAloneRejected()
    {
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.Control, Key.LeftCtrl));
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.Alt, Key.LeftAlt));
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.Shift, Key.LeftShift));
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.Windows, Key.LWin));
    }

    [Fact]
    public void BareLetterRejected()
    {
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.None, Key.S));
    }

    [Fact]
    public void ProducesTextForValidCombo()
    {
        Assert.Equal("Ctrl+S", HotkeySniffer.TryMake(ModifierKeys.Control, Key.S));
        Assert.Equal("Ctrl+Alt+F5", HotkeySniffer.TryMake(ModifierKeys.Control | ModifierKeys.Alt, Key.F5));
        Assert.Equal("Win+Shift+T", HotkeySniffer.TryMake(ModifierKeys.Windows | ModifierKeys.Shift, Key.T));
    }

    [Fact]
    public void EscapeIsCancel()
    {
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.None, Key.Escape));
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.Control, Key.Escape));
    }

    /// <summary>
    /// Alt 组合在 WPF 里 e.Key 恒为 Key.System，真主键在 e.SystemKey。
    /// MainKey 负责这层映射，浮窗只管把它交给 TryMake。
    /// </summary>
    [Fact]
    public void SystemKeyIsUnwrappedForAltCombos()
    {
        Assert.Equal(Key.F5, HotkeySniffer.MainKey(Key.System, Key.F5));
        Assert.Equal(Key.S, HotkeySniffer.MainKey(Key.System, Key.S));

        // 非 System 时原样返回，SystemKey 一律忽略（普通按键的 e.SystemKey 是 None）。
        Assert.Equal(Key.S, HotkeySniffer.MainKey(Key.S, Key.None));
        Assert.Equal(Key.LeftCtrl, HotkeySniffer.MainKey(Key.LeftCtrl, Key.R));

        // 直接喂 e.Key（不经过 MainKey）抓不出 Alt 组合 —— 这就是要绕开的老坑。
        Assert.Equal("Ctrl+Alt+F5",
            HotkeySniffer.TryMake(ModifierKeys.Control | ModifierKeys.Alt,
                HotkeySniffer.MainKey(Key.System, Key.F5)));
        Assert.Null(HotkeySniffer.TryMake(ModifierKeys.Control | ModifierKeys.Alt, Key.System));
    }
}

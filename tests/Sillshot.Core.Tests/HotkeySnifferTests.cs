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
}

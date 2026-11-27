using System.Windows.Input;

namespace Sillshot.Core;

/// <summary>
/// 热键嗅探：把"用户按下的修饰键 + 主键"变成可填进设置框的文本。
/// 纯逻辑，不碰 UI，便于单测。
/// </summary>
public static class HotkeySniffer
{
    /// <summary>按住这些键不算主键，只有它们时不构成组合。</summary>
    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin or
        Key.None;

    /// <summary>
    /// Alt 组合在 WPF 里 <c>e.Key</c> 恒为 <see cref="Key.System"/>，真正的主键在 <c>e.SystemKey</c>。
    /// 直接把 e.Key 交给 <see cref="TryMake"/> 会把 Ctrl+Alt+F5 嗅成 "System"
    /// （System 的虚拟键是 0，TryMake 判无效），Alt 组合永远抓不到。
    /// </summary>
    public static Key MainKey(Key key, Key systemKey) => key == Key.System ? systemKey : key;

    /// <summary>
    /// 组合有效则返回 "Ctrl+Alt+S" 这类文本；无效返回 null。
    /// 规则：至少一个修饰键 + 一个非修饰主键；Esc 一律视为取消。
    /// </summary>
    public static string? TryMake(ModifierKeys modifiers, Key key)
    {
        if (key == Key.Escape) return null;
        if (IsModifierKey(key)) return null;
        if (modifiers == ModifierKeys.None) return null;

        var mods = (uint)modifiers;
        var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        if (vk == 0) return null;

        return HotkeyGesture.Format(mods, vk);
    }
}

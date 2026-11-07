namespace Sillshot.Core;

/// <summary>
/// 「光标悬停自动识别窗口/控件」的采纳策略（v0.4.1，纯逻辑，可单测）。
///
/// v0.3.2 时这里判的是顶层窗口的矩形尺寸；v0.4.1 改用 UI Automation，
/// 能精确到控件级（实测在记事本上拿到的是 Document 文本编辑区，不是整个 Window），
/// 于是多了"这个控件类型值不值得当作要截的区域"这一层判断。
///
/// 拒绝 ScrollBar / TitleBar / MenuItem 这类：太窄或是纯装饰，选中它们没有意义。
/// </summary>
public static class WindowPickPolicy
{
    /// <summary>UIA 控件类型是否值得当作"要截的区域"。</summary>
    /// <remarks>
    /// 入参兼容 <c>AutomationControlType.ProgrammaticName</c> 的形式（形如
    /// <c>"ControlType.Document"</c>），也兼容不带前缀的裸名字；大小写不敏感。
    /// null / 空串 / 纯空白 一律不采纳。
    /// </remarks>
    public static bool IsAdoptableControlType(string? controlTypeName)
    {
        if (string.IsNullOrWhiteSpace(controlTypeName)) return false;

        var name = controlTypeName.Trim();
        const string prefix = "ControlType.";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            name = name[prefix.Length..];
        }

        return name.ToLowerInvariant() switch
        {
            "window" or "pane" or "document" or "group" or "custom" or "image" => true,
            _ => false,
        };
    }
}

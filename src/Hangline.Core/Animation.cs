namespace Hangline.Core;

/// <summary>纯逻辑的字体选择。</summary>
public static class Animation
{
    /// <summary>首选可用就用它；否则按 微软雅黑 → Segoe UI → 列表第一个 回退。</summary>
    public static string PickFontFamily(IEnumerable<string> installed, string preferred)
    {
        var list = installed.ToList();
        if (list.Count == 0) return preferred;

        if (list.Contains(preferred)) return preferred;
        foreach (var candidate in new[] { "Microsoft YaHei UI", "Microsoft YaHei", "Segoe UI" })
        {
            if (list.Contains(candidate)) return candidate;
        }
        return list[0];
    }
}

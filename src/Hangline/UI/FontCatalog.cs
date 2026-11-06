namespace Hangline.UI;

using Hangline.Diagnostics;

/// <summary>
/// 本机已装字体族名的唯一来源：App 构造 <see cref="Line.PegOptions"/>、
/// 设置窗填充便笺字体下拉都走这里，避免两处各自枚举（还可能枚举出不同顺序）。
///
/// 枚举 <c>Fonts.SystemFontFamilies</c> 在装了成百上千字体的机器上要几百毫秒，
/// 结果在整个进程生命周期里不变，所以第一次取完就缓存；取不到只返回空表并记日志，
/// 让 <see cref="Core.Animation.PickFontFamily"/> 走「直接用首选值」的兜底，
/// 而不是让设置窗或启动流程崩掉。
/// </summary>
internal static class FontCatalog
{
    private static IReadOnlyList<string>? _cached;

    public static IReadOnlyList<string> Installed()
    {
        if (_cached is not null) return _cached;

        try
        {
            _cached = System.Windows.Media.Fonts.SystemFontFamilies
                .Select(family => family.Source)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.CurrentCultureIgnoreCase)
                .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            // 取不到字体列表不该让程序起不来：交给 PegOptions 按首选值直用。
            Log.Error("枚举系统字体失败，便笺字体回退到默认", ex);
            _cached = Array.Empty<string>();
        }

        return _cached;
    }
}

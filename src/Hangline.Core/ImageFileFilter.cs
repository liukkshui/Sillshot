using System.IO;

namespace Hangline.Core;

/// <summary>
/// 从资源管理器拖进来的文件是不是一张能挂上绳子的图。
/// 放在 Core 里是为了让扩展名判断有一份可测的单一实现：窗口侧的 <c>IsImagePath</c>
/// 只是把它接到 UI 上，不再各写一套字符串比较。
/// </summary>
public static class ImageFileFilter
{
    public static readonly IReadOnlyList<string> SupportedExtensions = new[]
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"
    };

    public static bool IsSupported(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        var extension = Path.GetExtension(path);
        if (extension.Length == 0) return false;

        foreach (var supported in SupportedExtensions)
        {
            if (string.Equals(extension, supported, StringComparison.OrdinalIgnoreCase)) return true;
        }

        return false;
    }

    /// <summary>一次拖多个文件时取第一个能挂的；都不行返回 null。</summary>
    public static string? FirstSupported(IEnumerable<string>? paths)
    {
        if (paths is null) return null;
        foreach (var path in paths)
        {
            if (IsSupported(path)) return path;
        }

        return null;
    }
}

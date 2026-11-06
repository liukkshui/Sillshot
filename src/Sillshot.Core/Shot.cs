using System.Windows.Media.Imaging;

namespace Sillshot.Core;

public enum ShotKind { Image, Text }

public sealed class Shot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required BitmapSource Image { get; init; }
    public DateTime CreatedAt { get; init; }
    public bool Pinned { get; set; }

    // 条目种类：Image 为截图，Text 为文本卡片。文本条目 Image 为 null（用 null! 绕过 required）。
    public ShotKind Kind { get; init; } = ShotKind.Image;
    public string? Text { get; init; }

    // 按实际像素格式估算，而不是假定 32bpp：24bpp 会高估 1/3，8bpp 灰度会高估 4 倍，
    // 那样内存预算会提前淘汰好好的截图。文本条目不占像素，归零。
    public long ApproxBytes => Kind == ShotKind.Image && Image is not null
        ? (long)Image.PixelWidth * Image.PixelHeight * ((Image.Format.BitsPerPixel + 7) / 8)
        : 0;

    public string? TempPath { get; set; }

    // 最近使用时间，用于 LRU 淘汰（当前 Trim 按队龄，保留该字段供后续 LRU 策略用）。
    public DateTime LastUsed { get; set; }

    // 入队序号，仅用于撤销时按 (CreatedAt, Seq) 稳定恢复队龄；时钟精度不足时靠它区分先后。
    internal long Seq { get; init; }
}

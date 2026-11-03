using System.Windows.Media.Imaging;

namespace Sillshot.Core;

public sealed class Shot
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required BitmapSource Image { get; init; }
    public DateTime CreatedAt { get; init; }
    public bool Pinned { get; set; }

    // 按实际像素格式估算，而不是假定 32bpp：24bpp 会高估 1/3，8bpp 灰度会高估 4 倍，
    // 那样内存预算会提前淘汰好好的截图。
    public long ApproxBytes =>
        (long)Image.PixelWidth * Image.PixelHeight * ((Image.Format.BitsPerPixel + 7) / 8);

    public string? TempPath { get; set; }

    // 入队序号，仅用于撤销时按 (CreatedAt, Seq) 稳定恢复队龄；时钟精度不足时靠它区分先后。
    internal long Seq { get; init; }
}

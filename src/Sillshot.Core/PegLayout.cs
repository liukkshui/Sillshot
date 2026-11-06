namespace Sillshot.Core;

/// <summary>相框与便笺的尺寸换算（纯函数，便于单测）。</summary>
public static class PegLayout
{
    /// <summary>条子总高（DIP）。图片高度上限按它的百分比算。</summary>
    public const double LineHeight = 220;

    /// <summary>把设置里的百分比换算成相框最大高度（DIP）。</summary>
    public static double MaxFrameHeight(int percent) =>
        LineHeight * Math.Clamp(percent, 10, 100) / 100.0;

    /// <summary>便笺字号夹在 9~16。</summary>
    public static int NoteFontSize(int size) => Math.Clamp(size, 9, 16);
}

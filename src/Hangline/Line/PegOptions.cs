namespace Hangline.Line;

using System.Windows.Media;
using Hangline.Core;

/// <summary>
/// 相框/便笺的渲染选项，来自设置。PegView 在构造时拿一份快照：
/// 相框尺寸（图片最大高度）与便笺字体/字号/粗细/倾斜都从这里读，不再写死常量。
/// </summary>
public sealed record PegOptions
{
    /// <summary>
    /// 图片相框的最大高度（DIP）。由 <see cref="PegLayout.MaxFrameHeight"/> 按设置里的
    /// 高度百分比换算（默认 40% → 88）。比它更小的图保持原尺寸，绝不放大。
    /// </summary>
    public double MaxFrameHeight { get; init; } = 88;

    /// <summary>便笺字体族；已由 <see cref="Animation.PickFontFamily"/> 校验成本机可用的名字。</summary>
    public string FontFamily { get; init; } = "Microsoft YaHei UI";

    /// <summary>便笺字号；已由 <see cref="PegLayout.NoteFontSize"/> 夹到 9~16。</summary>
    public int FontSize { get; init; } = 11;

    public bool Bold { get; init; }
    public bool Italic { get; init; }

    /// <summary>
    /// 条子弹出后的停留时间（毫秒）。LineWindow 用它当"别急着收起"的宽限期，
    /// 由设置里的秒数经 <see cref="DwellTime.DwellMs"/> 换算并夹紧。
    /// </summary>
    public int DwellMs { get; init; } = DwellTime.DwellMs(DwellTime.DefaultSeconds);

    public static PegOptions Default { get; } = new();

    /// <summary>
    /// 从设置构造。字体族按本机已装字体回退（首选不可用 → 微软雅黑 → Segoe UI），
    /// 高度百分比与字号都走 Core 的纯函数夹紧，调用方不用再各自 clamp。
    /// </summary>
    public static PegOptions FromSettings(AppSettings settings, IEnumerable<string> installedFamilies) => new()
    {
        // 便笺字号/高度上限的换算规则只在 PegLayout 里定义一份，避免 UI 与视图两处漂移。
        MaxFrameHeight = PegLayout.MaxFrameHeight(settings.HeightLimitPercent),
        // 全限定：Hangline.Core.Animation 与 System.Windows.Media.Animation 同名，
        // 谁以后在本文件加一个 using 就会歧义，这里写死不靠命名空间解析。
        FontFamily = Hangline.Core.Animation.PickFontFamily(installedFamilies, settings.NoteFontFamily),
        FontSize = PegLayout.NoteFontSize(settings.NoteFontSize),
        Bold = settings.NoteBold,
        Italic = settings.NoteItalic,
        // 停留时间：秒进、毫秒出，夹紧规则只在 DwellTime 里有一份。
        DwellMs = DwellTime.DwellMs(settings.LineDwellSeconds),
    };
}

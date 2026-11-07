namespace Sillshot.Core;

using System.Text.Json.Serialization;

/// <summary>运行时设置；存成 JSON，TokenStore 从 %APPDATA%\Sillshot\settings.json 读取。</summary>
public sealed class AppSettings
{
    public string HotkeyCapture { get; set; } = "Ctrl+Alt+S";
    public string HotkeyToggleLine { get; set; } = "Ctrl+Alt+T";

    /// <summary>长截图热键（v0.4.0）。</summary>
    public string HotkeyScrollCapture { get; set; } = "Ctrl+Alt+L";
    public int MaxShots { get; set; } = 100;    // 上限（兼容旧名，语义=上限）
    [JsonIgnore]  // 别名；持久化走底层 MaxShots，避免序列化时 setter 反把值 clamp 回 50
    public int MaxItems { get => MaxShots; set => MaxShots = Math.Clamp(value, 50, 500); }
    public int VisibleCount { get; set; } = 5;
    public int ClearHours { get; set; } = 12;
    public int TtlMinutes { get; set; } = 30;
    public bool WriteTempFiles { get; set; } = true;
    public bool LaunchAtLogin { get; set; }
    public string Language { get; set; } = "zh-CN";

    // --- v3.0 ---

    /// <summary>截图落库后是否自动让晾衣绳弹出。</summary>
    public bool AutoShowOnScreenshot { get; set; } = true;

    /// <summary>复制文本落库后是否自动让晾衣绳弹出（与截图开关分开）。</summary>
    public bool AutoShowOnCopy { get; set; } = true;

    /// <summary>相框最大高度占条子总高（<see cref="PegLayout.LineHeight"/>）的百分比；20~90 由 UI 约束。</summary>
    public int HeightLimitPercent { get; set; } = 40;

    /// <summary>便笺字体族；实际使用时经 <see cref="Animation.PickFontFamily"/> 校验回退。</summary>
    public string NoteFontFamily { get; set; } = "Microsoft YaHei UI";

    /// <summary>便笺字号；读取后经 <see cref="PegLayout.NoteFontSize"/> 夹到 9~16。</summary>
    public int NoteFontSize { get; set; } = 11;

    public bool NoteBold { get; set; }

    public bool NoteItalic { get; set; }

    /// <summary>
    /// 绳子/夹子配色：<c>auto</c>=按桌面亮度自动切；<c>light</c>=固定亮色；
    /// <c>dark</c>=固定暗色；<c>grey</c>=固定中性灰（双色描边，深浅背景都看得清）。
    /// </summary>
    public string LineColorMode { get; set; } = LineColorModeValue.Auto;

    // --- v0.3.1 ---

    /// <summary>
    /// 晾衣绳弹出后的「停留时间」（秒）：这段时间内即使光标不在绳上也不会收起，
    /// 留出看见刚截的图/刚复制文本的时间。读取后经 <see cref="DwellTime.ClampSeconds"/> 夹紧。
    /// 旧 settings.json 缺这一项时读成默认 1.5 秒。
    /// </summary>
    public double LineDwellSeconds { get; set; } = DwellTime.DefaultSeconds;
}

/// <summary>配色模式的取值与解析（字符串进 JSON，这里集中管，免得各处散落魔法值）。</summary>
public static class LineColorModeValue
{
    public const string Auto = "auto";
    public const string Light = "light";
    public const string Dark = "dark";
    public const string Grey = "grey";

    /// <summary>解析用户填的字符串；无法识别时回退到 auto。</summary>
    public static string Normalize(string? value)
    {
        var v = (value ?? "").Trim().ToLowerInvariant();
        return v switch
        {
            Light => Light,
            Dark => Dark,
            Grey => Grey,
            _ => Auto,
        };
    }

    /// <summary>给设置界面用的中文标签。</summary>
    public static string Describe(string value) => Normalize(value) switch
    {
        Light => "固定亮色",
        Dark => "固定暗色",
        Grey => "中性灰（推荐，深浅背景都清楚）",
        _ => "自动识别桌面深浅",
    };
}

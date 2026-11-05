namespace Hangline.Core;

/// <summary>运行时设置；存成 JSON，TokenStore 从 %APPDATA%\Hangline\settings.json 读取。</summary>
public sealed class AppSettings
{
    public string HotkeyCapture { get; set; } = "Ctrl+Alt+S";
    public string HotkeyToggleLine { get; set; } = "Ctrl+Alt+T";
    public int MaxShots { get; set; } = 20;
    public int TtlMinutes { get; set; } = 30;
    public bool WriteTempFiles { get; set; } = true;
    public bool LaunchAtLogin { get; set; }
    public string Language { get; set; } = "zh-CN";
}
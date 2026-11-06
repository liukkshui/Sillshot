namespace Sillshot.Core;

/// <summary>
/// <see cref="ClipboardWatcher"/> 的纯判定逻辑，抽出来便于单元测试（真实剪贴板/序列号
/// 不适合单测）：自产抑制、同文去重、空白过滤、超长截断都在这。
///
/// 约定：
/// - 返回 null 表示不应上绳；否则返回应写入 store 的文本（可能已按限截断）。
/// - 去重键用原始文本（截断前）——同一段长文本在 5s 内重复复制应合并。
/// - 自产抑制：本程序主动 set 到剪贴板的文本（如单击复制便笺）放大一条 5s 抑制窗，
///   期间任何剪贴板文本变化都忽略，阻断“复制便笺 → 又自动上绳一张”的循环。
/// </summary>
public sealed class ClipboardPolicy
{
    /// <summary>便笺正文上限：超长文本只保留前这么多字，与 brief 的 2000 一致。</summary>
    public const int MaxTextLength = 2000;

    private static readonly TimeSpan DedupeWindow = TimeSpan.FromSeconds(5);

    private readonly IClock _clock;
    private string? _lastRawText;
    private DateTime _lastRawAt = DateTime.MinValue;

    public ClipboardPolicy(IClock clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>
    /// 判定一段剪贴板文本是否应上绳。<paramref name="suppressTextUntilUtc"/> 为自产抑制
    /// 截止时刻（UTC；<see cref="DateTime.MinValue"/> 表示未自产）。返回可写入的文本或 null。
    /// </summary>
    public string? Evaluate(string? rawText, DateTime suppressTextUntilUtc)
    {
        if (string.IsNullOrWhiteSpace(rawText)) return null;

        var now = _clock.Now;
        if (now < suppressTextUntilUtc) return null;   // 本程序刚自产，忽略本轮
        if (rawText == _lastRawText && now - _lastRawAt < DedupeWindow) return null;

        _lastRawText = rawText;
        _lastRawAt = now;

        return rawText.Length > MaxTextLength ? rawText[..MaxTextLength] : rawText;
    }
}
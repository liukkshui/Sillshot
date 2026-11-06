using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Diagnostics;

namespace Hangline.Services;

/// <summary>
/// 轮询系统剪贴板序列号，检测到外部复制的新文本时自动挂一张文本便笺上绳。
/// 每 <see cref="IntervalMs"/> 毫秒用 <see cref="GetClipboardSequenceNumber"/> 看剪贴板是否
/// 变过；仅在变化且是“新文本”时才入队。判定逻辑（自产抑制、同文去重、长度截断）
/// 抽到 <see cref="ClipboardPolicy"/> 便于测试，这里只做真实剪贴板 IO 与定时。
/// </summary>
public sealed class ClipboardWatcher : IDisposable
{
    private const int IntervalMs = 400;

    private uint _lastSeq;
    private readonly ShotStore _store;
    private readonly IClock _clock;
    private readonly ClipboardPolicy _policy;
    private readonly DispatcherTimer _timer;

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint GetClipboardSequenceNumber();

    public ClipboardWatcher(ShotStore store, IClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
        _clock = clock ?? new SystemClock();
        _policy = new ClipboardPolicy(_clock);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IntervalMs) };
        _timer.Tick += OnTick;
    }

    public void Start()
    {
        _lastSeq = GetClipboardSequenceNumber();
        _timer.Start();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            // 剪贴板是全局单例，可能被别的进程短暂占用（CLIPBRD_E_CANT_OPEN），本轮失败下次再试。
            var seq = GetClipboardSequenceNumber();
            if (seq == _lastSeq) return;
            _lastSeq = seq;

            if (!Clipboard.ContainsText() || Clipboard.ContainsImage()) return;

            var text = Clipboard.GetText();
            var fit = _policy.Evaluate(text, ClipboardService.SuppressTextUntil);
            if (fit is null) return;

            var shot = _store.AddText(fit);
            Log.Info($"文本上绳 shot={shot.Id} len={text.Length}");
        }
        catch (Exception ex)
        {
            Log.Error("剪贴板监听失败", ex);   // 剪贴板被占等，下次再试
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
    }
}
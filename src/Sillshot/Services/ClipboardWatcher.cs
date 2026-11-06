using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Sillshot.Core;
using Sillshot.Diagnostics;

namespace Sillshot.Services;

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

    /// <summary>
    /// 一段外部文本成功上绳后触发。弹出条子与否由订阅方（App）按设置决定，
    /// watcher 自己不做任何 UI 动作。DispatcherTimer 在创建它的线程（UI 线程）上
    /// tick，所以订阅者在 UI 线程上被调用，无需再 marshal。
    /// </summary>
    public event Action? TextHung;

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
            // 只有真的挂上了才通知；订阅方内部再按 AutoShowOnCopy 决定弹不弹。
            TextHung?.Invoke();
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
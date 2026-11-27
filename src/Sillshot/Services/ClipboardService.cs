using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using Sillshot.Diagnostics;

namespace Sillshot.Services;

/// <summary>
/// 把截图放进剪贴板。剪贴板是全局单例资源，别的进程（微信、Office）正开着时
/// SetImage 会抛 CLIPBRD_E_CANT_OPEN，所以重试几次；实在不行如实返回 false 让调用方决定。
/// </summary>
public static class ClipboardService
{
    private const int Attempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan SuppressWindow = TimeSpan.FromSeconds(5);

    /// <summary>
    /// 本程序最后一次主动 set 文本到剪贴板的抑制截止时刻。<see cref="ClipboardWatcher"/> 在
    /// 这段时间里忽略剪贴板变化，避免“单击复制便笺 → 又自动上绳一张”的循环。用本地时间
    /// （与 <see cref="SystemClock"/> 的 <c>DateTime.Now</c> 同基准），否则与时区偏移相减会
    /// 让抑制窗失效。每次成功写出就续一次窗口。
    /// </summary>
    public static DateTime SuppressTextUntil { get; private set; } = DateTime.MinValue;

    private static void MarkSelfProduced() =>
        SuppressTextUntil = DateTime.Now + SuppressWindow;

    public static bool TrySetImage(BitmapSource image)
    {
        if (TrySetImage(image, out var error)) return true;

        Log.Error($"写入剪贴板失败：{error}");
        return false;
    }

    /// <summary>失败时把具体原因（HRESULT/异常消息）交给调用方，由它带上截图 id 记日志。</summary>
    public static bool TrySetImage(BitmapSource image, out string? error)
    {
        ArgumentNullException.ThrowIfNull(image);

        error = null;
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                Clipboard.SetImage(image);
                return true;
            }
            catch (ExternalException ex)
            {
                // COMException 是 ExternalException 的子类；剪贴板被占用时等一会儿再抢。
                error = $"第 {attempt}/{Attempts} 次失败 0x{ex.HResult:X8}: {ex.Message}";
                if (attempt < Attempts) Thread.Sleep(RetryDelay);
            }
            catch (Exception ex)
            {
                // 非“被占用”类错误（线程模型/参数等）重试也不会好，直接如实返回。
                error = $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";
                return false;
            }
        }

        return false;
    }

    public static bool TrySetText(string text, out string? error)
    {
        error = null;
        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                MarkSelfProduced();
                return true;
            }
            catch (ExternalException ex)
            {
                // COMException 是 ExternalException 的子类；剪贴板被占用时等一会儿再抢。
                error = $"第 {attempt}/{Attempts} 次失败 0x{ex.HResult:X8}: {ex.Message}";
                if (attempt < Attempts) Thread.Sleep(RetryDelay);
            }
            catch (Exception ex)
            {
                // 非“被占用”类错误（线程模型/参数等）重试也不会好，直接如实返回。
                error = $"{ex.GetType().Name} 0x{ex.HResult:X8}: {ex.Message}";
                return false;
            }
        }

        return false;
    }
}

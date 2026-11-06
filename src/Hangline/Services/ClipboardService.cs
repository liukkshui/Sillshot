using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media.Imaging;
using Hangline.Diagnostics;

namespace Hangline.Services;

/// <summary>
/// 把截图放进剪贴板。剪贴板是全局单例资源，别的进程（微信、Office）正开着时
/// SetImage 会抛 CLIPBRD_E_CANT_OPEN，所以重试几次；实在不行如实返回 false 让调用方决定。
/// </summary>
public static class ClipboardService
{
    private const int Attempts = 3;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(100);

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

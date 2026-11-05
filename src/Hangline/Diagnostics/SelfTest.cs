using System.IO;
using System.Windows.Media.Imaging;
using Hangline.Capture;
using Hangline.Core;
using Hangline.Services;

namespace Hangline.Diagnostics;

/// <summary>
/// 冒烟自检：<c>--selftest</c> 触发，走一遍核心管线（抓虚拟屏 → 入队 → 剪贴板往返 →
/// 移除 → 撤销），断言关键不变式，全程不弹窗口、不建常驻状态。
/// WinExe 没有控制台，每步结果追加写进
/// <c>%LOCALAPPDATA%\Hangline\logs\selftest.txt</c>，返回失败步数作为进程退出码。
/// </summary>
public static class SelfTest
{
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Hangline", "logs", "selftest.txt");

    private static BitmapSource _frame = null!;
    private static ShotStore? _store;
    private static Shot? _shot;

    /// <summary>返回失败步数：0 = 全部通过，供调用方作为 Shutdown 退出码。</summary>
    public static int Run()
    {
        var failures = 0;

        void Step(string name, Action body)
        {
            try
            {
                body();
                WriteLog($"PASS: {name}");
            }
            catch (Exception ex)
            {
                failures++;
                WriteLog($"FAIL: {name} — {ex.GetType().Name}: {ex.Message}");
            }
        }

        WriteLog($"===== Hangline 自检开始 {DateTime.Now:yyyy-MM-dd HH:mm:ss} =====");

        Step("抓一帧虚拟屏", () =>
        {
            var (image, _, _) = ScreenCapture.CaptureVirtualScreen();
            if (image.PixelWidth <= 0 || image.PixelHeight <= 0)
                throw new InvalidOperationException($"虚拟屏尺寸异常 {image.PixelWidth}x{image.PixelHeight}");
            _frame = image;
        });

        Step("构造 ShotStore 并入队", () =>
        {
            _store = new ShotStore(
                maxShots: 20,
                ttl: TimeSpan.FromMinutes(30),
                memoryBudgetBytes: 256L * 1024 * 1024,
                clock: new SystemClock());
            _shot = _store.Add(_frame);
            if (_store.Shots.Count != 1)
                throw new InvalidOperationException($"队列长度 {_store.Shots.Count} ≠ 1");
        });

        Step("写入剪贴板并读回比较尺寸", () =>
        {
            if (!ClipboardService.TrySetImage(_frame, out var error))
                throw new InvalidOperationException($"剪贴板写入失败：{error}");
            var back = System.Windows.Clipboard.GetImage();
            if (back is null ||
                back.PixelWidth != _frame.PixelWidth ||
                back.PixelHeight != _frame.PixelHeight)
                throw new InvalidOperationException(
                    $"读回尺寸 {back?.PixelWidth ?? -1}x{back?.PixelHeight ?? -1} ≠ {_frame.PixelWidth}x{_frame.PixelHeight}");
        });

        Step("移除并撤销恢复", () =>
        {
            if (!_store!.Remove(_shot!.Id))
                throw new InvalidOperationException("Remove 返回 false");
            if (_store.Shots.Count != 0)
                throw new InvalidOperationException($"移除后队列长度 {_store.Shots.Count} ≠ 0");
            if (!_store.Undo())
                throw new InvalidOperationException("Undo 返回 false");
            if (_store.Shots.Count != 1)
                throw new InvalidOperationException($"撤销后队列长度 {_store.Shots.Count} ≠ 1");
        });

        WriteLog(failures == 0
            ? $"===== 自检结束：全部通过 ====="
            : $"===== 自检结束：{failures} 步失败 =====");
        return failures;
    }

    private static void WriteLog(string message)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
            File.AppendAllText(LogPath, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // 自检日志写不进去就不写；不能因此让自检本身失败。
        }
    }
}
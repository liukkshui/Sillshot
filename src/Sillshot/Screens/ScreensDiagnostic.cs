using System.IO;
using System.Text;
using Sillshot.Diagnostics;
using Forms = System.Windows.Forms;

namespace Sillshot.Screens;

/// <summary>
/// <c>--screens</c> 诊断：把每块屏的物理边界、有效 DPI 和算出来的放置矩形追加到文件后退出。
/// 只读，不创建窗口；多屏现场没法单测，至少让用户能贴出这份真实数据。
/// </summary>
internal static class ScreensDiagnostic
{
    public static void Run()
    {
        var screens = Forms.Screen.AllScreens;
        var text = new StringBuilder();
        text.AppendLine($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] --screens {screens.Length} 块显示器");
        foreach (var screen in screens)
        {
            text.AppendLine("  " + MonitorGeometry.Describe(screen, MonitorGeometry.For(screen)));
        }

        var report = text.ToString();
        var candidates = new[]
        {
            // 首选和 Log 同目录；沙箱里这里可能不可写，必须能退到 TEMP。
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Sillshot", "logs", "screens.txt"),
            Path.Combine(Path.GetTempPath(), "sillshot-screens.txt")
        };

        foreach (var path in candidates)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path, report, Encoding.UTF8);
                Log.Info($"显示器诊断写入 {path}");
                return;
            }
            catch (Exception ex)
            {
                // 换下一个候选路径；两个都失败也只能安静退出（退出码仍是 0）。
                Log.Error($"显示器诊断写入失败 {path}", ex);
            }
        }
    }
}

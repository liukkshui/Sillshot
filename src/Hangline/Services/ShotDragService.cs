using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Hangline.Core;
using Hangline.Diagnostics;

namespace Hangline.Services;

/// <summary>
/// 把相框拖出去：位图 + （可选的）临时 PNG 文件。条子窗口没有实体背景、靠 region 决定
/// 可点区域，所以拖拽期间谁要显示“垃圾桶”由 <see cref="DragStarted"/> 通知，拖完
/// <see cref="DragEnded"/> 收走。
/// </summary>
public static class ShotDragService
{
    private const int CleanupAgeHours = 24;

    /// <summary>拖拽开始时触发，参数是这次拖的截图 id。</summary>
    public static event Action<Guid>? DragStarted;

    /// <summary>DoDragDrop 返回（无论落在哪）后触发。</summary>
    public static event Action? DragEnded;

    /// <summary>正在拖的截图 id；没在拖时为 null。垃圾桶靠它决定接不接。</summary>
    public static Guid? CurrentShotId { get; private set; }

    public static string CacheDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hangline", "cache");

    /// <summary>把位图写成 PNG 供资源管理器/浏览器接收；返回文件路径。</summary>
    public static string WriteTemp(BitmapSource image)
    {
        ArgumentNullException.ThrowIfNull(image);

        Directory.CreateDirectory(CacheDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
        var path = Path.Combine(CacheDir, $"shot-{stamp}.png");
        // 同一毫秒里连开两次（双击/拖拽）就加序号，绝不覆盖前一个文件。
        for (var i = 1; File.Exists(path); i++)
        {
            path = Path.Combine(CacheDir, $"shot-{stamp}-{i}.png");
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    /// <summary>把便笺文本写成 UTF-8 .txt 供资源管理器/文本编辑器接收；返回文件路径。</summary>
    public static string WriteTextTemp(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        Directory.CreateDirectory(CacheDir);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
        var path = Path.Combine(CacheDir, $"note-{stamp}.txt");
        for (var i = 1; File.Exists(path); i++)
        {
            path = Path.Combine(CacheDir, $"note-{stamp}-{i}.txt");
        }

        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>
    /// 按 id 从 store 重新取截图再拖——拖拽期间 store 可能已经把它淘汰/撤回了。
    /// 临时文件写不出来时只丢位图，拖拽本身仍然成立。
    /// </summary>
    public static DragDropEffects Drag(DependencyObject source, Guid shotId, ShotStore store, bool allowTempFile)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(store);

        var shot = store.Shots.FirstOrDefault(s => s.Id == shotId);
        if (shot is null)
        {
            Log.Info($"拖拽忽略：shot={shotId} 已不在架上");
            return DragDropEffects.None;
        }

        CurrentShotId = shotId;
        Stream? png = null;
        try
        {
            DragStarted?.Invoke(shotId);

            var data = new DataObject();

            // 文本便笺：只拖纯文本（CF_UNICODETEXT）。
            // 不生成临时 .txt —— 拖进任何输入框/聊天框都会变成真正的文字粘贴；
            // 代价是拖到桌面/资源管理器不会落成文件（它们只接受 CF_HDROP）。
            if (shot.Kind == ShotKind.Text)
            {
                data.SetText(shot.Text ?? string.Empty);

                var textEffects = DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
                Log.Info($"拖出结束(文本) shot={shot.Id} effects={textEffects}");
                return textEffects;
            }

            data.SetImage(shot.Image);

            // 浏览器/网页上传框更认 image/png 这一口；多给一份不吃亏。
            try
            {
                var buffer = new MemoryStream();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(shot.Image));
                encoder.Save(buffer);
                buffer.Position = 0;
                png = buffer;
                data.SetData("PNG", png, false);
            }
            catch (Exception ex)
            {
                Log.Debug($"准备 PNG 拖拽数据失败：{ex.Message}");
            }

            if (allowTempFile)
            {
                try
                {
                    // 缓存文件可能已被 CleanCache 删掉（24h 过期）或用户手动清了缓存目录。
                    // 此时 shot.TempPath 仍指向一个不存在的路径 —— 直接塞进 DataObject 的话，
                    // 桌面/资源管理器会因为「文件不存在」拒绝接收，拖拽就"什么都没发生"。
                    // 所以必须校验存在性，失效就重新写一份。
                    if (shot.TempPath is null || !File.Exists(shot.TempPath))
                    {
                        shot.TempPath = WriteTemp(shot.Image);
                        Log.Debug($"拖拽临时文件已重建 shot={shot.Id} path={shot.TempPath}");
                    }

                    data.SetFileDropList(new StringCollection { shot.TempPath });
                }
                catch (Exception ex)
                {
                    // 缓存目录不可写（沙箱/权限）时退回只拖位图，不能连拖都拖不动。
                    Log.Error($"写拖拽临时文件失败，退回只拖位图 shot={shot.Id}", ex);
                }
            }

            var effects = DragDrop.DoDragDrop(source, data, DragDropEffects.Copy);
            Log.Info($"拖出结束 shot={shot.Id} effects={effects}");
            return effects;
        }
        catch (Exception ex)
        {
            Log.Error($"拖出失败 shot={shot.Id}", ex);
            return DragDropEffects.None;
        }
        finally
        {
            png?.Dispose();
            CurrentShotId = null;
            DragEnded?.Invoke();
        }
    }

    /// <summary>清掉 24 小时前的临时 PNG/便笺 .txt；启动时调一次。被占用删不掉的留着下次再说。</summary>
    public static int CleanCache()
    {
        try
        {
            if (!Directory.Exists(CacheDir)) return 0;

            var cutoff = DateTime.Now.AddHours(-CleanupAgeHours);
            var deleted = 0;
            // 截图 PNG + 便笺 .txt 一起清。
            foreach (var pattern in new[] { "shot-*.png", "note-*.txt" })
            {
                foreach (var file in Directory.EnumerateFiles(CacheDir, pattern))
                {
                    try
                    {
                        if (File.GetLastWriteTime(file) < cutoff)
                        {
                            File.Delete(file);
                            deleted++;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Debug($"删除缓存失败 {Path.GetFileName(file)}: {ex.Message}");
                    }
                }
            }

            Log.Info($"清理截图/便笺缓存：删除 {deleted} 个 {CleanupAgeHours}h 前的临时文件");
            return deleted;
        }
        catch (Exception ex)
        {
            Log.Error("清理截图缓存失败", ex);
            return 0;
        }
    }
}

using System.IO;
using System.Text.Json;

namespace Sillshot.Core;

public static class SettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new AppSettings();
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Options) ?? new AppSettings();
        }
        catch
        {
            // 损坏的 JSON 不能把程序打横：回退默认值，让用户重设。
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // 先写同目录的临时文件，再整体 Move 覆盖：若写入中途崩掉，只剩半截的临时文件，
        // 目标 settings.json 保持上一次的完整内容，不至于让下次 Load 把半截 JSON 当损坏回退默认。
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            File.Move(tmp, path, overwrite: true);
        }
        finally
        {
            // Move 成功前崩溃的话临时文件还在；尽力清掉，正常路径这行是 no-op。
            try { File.Delete(tmp); } catch { /* 清不掉不致命 */ }
        }
    }

    public static string GetDefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Sillshot", "settings.json");
}
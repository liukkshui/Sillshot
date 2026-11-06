using System.IO;
using Hangline.Core;
using Xunit;

public class SettingsStoreTests
{
    [Fact]
    public void RoundTrips()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hl-{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings { MaxShots = 30, TtlMinutes = 0, HotkeyCapture = "Ctrl+Shift+X" };
            SettingsStore.Save(s, path);
            var back = SettingsStore.Load(path);
            Assert.Equal(30, back.MaxShots);
            Assert.Equal(0, back.TtlMinutes);
            Assert.Equal("Ctrl+Shift+X", back.HotkeyCapture);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ReturnsDefaultsWhenMissing()
    {
        var s = SettingsStore.Load(Path.Combine(Path.GetTempPath(), $"nope-{Guid.NewGuid():N}.json"));
        Assert.Equal(100, s.MaxShots);
        Assert.Equal("Ctrl+Alt+S", s.HotkeyCapture);
        Assert.True(s.WriteTempFiles);
    }

    // --- Task 12 additions: defaults must be complete and stable ---

    [Fact]
    public void DefaultsCarryAllTaskFields()
    {
        var s = new AppSettings();
        Assert.Equal("Ctrl+Alt+S", s.HotkeyCapture);
        Assert.Equal("Ctrl+Alt+T", s.HotkeyToggleLine);
        Assert.Equal(100, s.MaxShots);
        Assert.Equal(30, s.TtlMinutes);
        Assert.True(s.WriteTempFiles);
        Assert.False(s.LaunchAtLogin);
        Assert.Equal("zh-CN", s.Language);
    }

    [Fact]
    public void RoundTripsEveryField()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hl-{Guid.NewGuid():N}.json");
        try
        {
            var s = new AppSettings
            {
                HotkeyCapture = "Ctrl+Shift+X",
                HotkeyToggleLine = "Ctrl+Alt+F9",
                MaxShots = 7,
                TtlMinutes = 0,
                WriteTempFiles = false,
                LaunchAtLogin = true,
                Language = "en-US"
            };
            SettingsStore.Save(s, path);
            var back = SettingsStore.Load(path);
            Assert.Equal("Ctrl+Shift+X", back.HotkeyCapture);
            Assert.Equal("Ctrl+Alt+F9", back.HotkeyToggleLine);
            Assert.Equal(7, back.MaxShots);
            Assert.Equal(0, back.TtlMinutes);
            Assert.False(back.WriteTempFiles);
            Assert.True(back.LaunchAtLogin);
            Assert.Equal("en-US", back.Language);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LoadCorruptFileFallsBackToDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hl-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{{{ not json at all !!!");
            var s = SettingsStore.Load(path);
            Assert.Equal(100, s.MaxShots);
            Assert.Equal("Ctrl+Alt+S", s.HotkeyCapture);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SaveCreatesMissingDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hl-dir-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "sub", "settings.json");
        try
        {
            SettingsStore.Save(new AppSettings(), path);
            Assert.True(File.Exists(path));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void SaveLeavesNoTempLeftoverAndProducesLoadableFile()
    {
        // 原子写承诺：Save 结束后只有目标文件，不留 .tmp 半截档（写中断时才可能留，最后也会尽力清）。
        var dir = Path.Combine(Path.GetTempPath(), $"hl-tmp-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "settings.json");
        try
        {
            SettingsStore.Save(new AppSettings { MaxShots = 42 }, path);

            Assert.True(File.Exists(path));
            Assert.Empty(Directory.EnumerateFiles(dir, "*.tmp"));
            Assert.Equal(42, SettingsStore.Load(path).MaxShots);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
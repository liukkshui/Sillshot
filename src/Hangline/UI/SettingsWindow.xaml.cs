using System.Windows;
using Hangline.Core;

namespace Hangline.UI;

public partial class SettingsWindow : Window
{
    private readonly AppSettings _settings;
    private readonly string _path;
    private readonly Func<AppSettings, bool> _applyHotkeys;

    public SettingsWindow(AppSettings settings, string path, Func<AppSettings, bool> applyHotkeys)
    {
        InitializeComponent();
        _settings = settings;
        _path = path;
        _applyHotkeys = applyHotkeys;
        CaptureKey.Text = settings.HotkeyCapture;
        ToggleKey.Text = settings.HotkeyToggleLine;
        MaxShots.Value = settings.MaxShots;
        Ttl.Text = settings.TtlMinutes.ToString();
        MaxShots.ValueChanged += (_, _) =>
            MaxShotsLabel.Text = $"绳上最多保留：{(int)MaxShots.Value} 张";
        MaxShotsLabel.Text = $"绳上最多保留：{settings.MaxShots} 张";
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var next = new AppSettings
        {
            HotkeyCapture = CaptureKey.Text.Trim(),
            HotkeyToggleLine = ToggleKey.Text.Trim(),
            MaxShots = (int)MaxShots.Value,
            TtlMinutes = int.TryParse(Ttl.Text.Trim(), out var t) ? Math.Clamp(t, 0, 1440) : _settings.TtlMinutes,
            WriteTempFiles = _settings.WriteTempFiles,
            LaunchAtLogin = _settings.LaunchAtLogin,
            Language = _settings.Language
        };

        if (!HotkeyGesture.TryParse(next.HotkeyCapture, out _, out _) ||
            !HotkeyGesture.TryParse(next.HotkeyToggleLine, out _, out _))
        {
            MessageBox.Show("热键格式不对，例如 Ctrl+Alt+S。", "晾图", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_applyHotkeys(next))
        {
            MessageBox.Show("热键被其他程序占用了，换一个试试。", "晾图", MessageBoxButton.OK, MessageBoxImage.Warning);
            _applyHotkeys(_settings);   // 回滚到旧热键
            return;
        }

        SettingsStore.Save(next, _path);
        DialogResult = true;
        Close();
    }
}
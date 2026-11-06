using System.Windows;
using System.Windows.Controls;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Startup;

namespace Sillshot.UI;

public partial class SettingsWindow : Window
{
    // 下拉项的索引 ↔ 模式字符串。顺序与 XAML 里的 ComboBoxItem 一致。
    private static readonly string[] Modes =
    {
        LineColorModeValue.Auto,
        LineColorModeValue.Grey,
        LineColorModeValue.Light,
        LineColorModeValue.Dark,
    };

    private static readonly string[] Hints =
    {
        "每次展开前采样桌面亮度，深色桌面用白绳、浅色桌面用黑绳。",
        "双色描边（深灰轮廓 + 浅灰内芯），任何背景下都能看清，最省心。",
        "始终用白绳白夹子，适合深色壁纸。",
        "始终用近黑绳，适合浅色壁纸。",
    };

    private readonly AppSettings _settings;
    private readonly string _path;
    private readonly Func<AppSettings, bool> _applyHotkeys;

    /// <summary>嗅探时的可用性探测（组合键文本 → 是否没被别的程序占用）；null 表示不探测。</summary>
    private readonly Func<string, bool>? _probeAvailable;

    /// <summary>嗅探期间挂起本进程全局热键；返回的委托负责恢复它们。</summary>
    private readonly Func<Action>? _suspendHotkeys;

    public SettingsWindow(
        AppSettings settings,
        string path,
        Func<AppSettings, bool> applyHotkeys,
        Func<string, bool>? probeAvailable = null,
        Func<Action>? suspendHotkeys = null)
    {
        InitializeComponent();
        _settings = settings;
        _path = path;
        _applyHotkeys = applyHotkeys;
        _probeAvailable = probeAvailable;
        _suspendHotkeys = suspendHotkeys;
        CaptureKey.Text = settings.HotkeyCapture;
        ToggleKey.Text = settings.HotkeyToggleLine;
        MaxShots.Value = settings.MaxShots;
        VisibleCount.Value = settings.VisibleCount;
        ClearHours.Text = settings.ClearHours.ToString();
        Ttl.Text = settings.TtlMinutes.ToString();
        MaxShots.ValueChanged += (_, _) =>
            MaxShotsLabel.Text = $"绳上最多保留：{(int)MaxShots.Value} 张";
        MaxShotsLabel.Text = $"绳上最多保留：{settings.MaxShots} 张";
        VisibleCount.ValueChanged += (_, _) =>
            VisibleCountLabel.Text = $"绳上同时显示：{(int)VisibleCount.Value} 张";
        VisibleCountLabel.Text = $"绳上同时显示：{settings.VisibleCount} 张";

        LineColor.SelectedIndex = IndexOf(settings.LineColorMode);
        UpdateLineColorHint();
        LineColor.SelectionChanged += (_, _) => UpdateLineColorHint();
        LaunchAtLogin.IsChecked = settings.LaunchAtLogin;
        AutoShowShot.IsChecked = settings.AutoShowOnScreenshot;
        AutoShowCopy.IsChecked = settings.AutoShowOnCopy;
    }

    private static int IndexOf(string mode)
    {
        var normalized = LineColorModeValue.Normalize(mode);
        var index = Array.IndexOf(Modes, normalized);
        return index >= 0 ? index : 0;
    }

    private void OnSniffCapture(object sender, RoutedEventArgs e) => SniffInto(CaptureKey);

    private void OnSniffToggle(object sender, RoutedEventArgs e) => SniffInto(ToggleKey);

    /// <summary>
    /// 弹嗅探浮窗，抓到的组合键写回目标输入框。取消（返回 null）时不动输入框。
    ///
    /// 嗅探期间要临时挂起本进程的全局热键，两个原因都绕不开：
    /// 1) 否则用户按到自己当前的热键，消息会被系统当成全局热键投给我们的 HWND，
    ///    浮窗根本收不到这次按键（更糟的是顺手触发了截图）；
    /// 2) 这样试注册探测才不会被自己的注册撞成假「已被占用」。
    /// 恢复必须放 finally：浮窗里出任何岔子都不能把用户的全局热键弄丢。
    /// </summary>
    private void SniffInto(TextBox target)
    {
        var resume = _suspendHotkeys?.Invoke();
        try
        {
            var picked = new HotkeySnifferWindow(_probeAvailable).Pick();
            if (picked is null) return;
            target.Text = picked;
        }
        finally
        {
            resume?.Invoke();
        }
    }

    private void UpdateLineColorHint()
    {
        var index = Math.Clamp(LineColor.SelectedIndex, 0, Hints.Length - 1);
        LineColorHint.Text = Hints[index];
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var next = new AppSettings
        {
            HotkeyCapture = CaptureKey.Text.Trim(),
            HotkeyToggleLine = ToggleKey.Text.Trim(),
            MaxShots = (int)MaxShots.Value,
            VisibleCount = (int)VisibleCount.Value,
            ClearHours = int.TryParse(ClearHours.Text.Trim(), out var ch) ? Math.Clamp(ch, 0, 24 * 365) : _settings.ClearHours,
            TtlMinutes = int.TryParse(Ttl.Text.Trim(), out var t) ? Math.Clamp(t, 0, 1440) : _settings.TtlMinutes,
            WriteTempFiles = _settings.WriteTempFiles,
            LaunchAtLogin = LaunchAtLogin.IsChecked == true,
            // 两个「自动弹出条子」开关各自独立：截图路径读 AutoShowOnScreenshot，文本路径读 AutoShowOnCopy。
            AutoShowOnScreenshot = AutoShowShot.IsChecked == true,
            AutoShowOnCopy = AutoShowCopy.IsChecked == true,
            Language = _settings.Language,
            // 便笺字体/高度上限暂时还没有本窗的控件：必须从旧设置原样继承，
            // 否则用户每点一次「保存」都会把这些值悄悄重置成默认（设置窗 → JSON 是整份覆盖）。
            HeightLimitPercent = _settings.HeightLimitPercent,
            NoteFontFamily = _settings.NoteFontFamily,
            NoteFontSize = _settings.NoteFontSize,
            NoteBold = _settings.NoteBold,
            NoteItalic = _settings.NoteItalic,
            LineColorMode = Modes[Math.Clamp(LineColor.SelectedIndex, 0, Modes.Length - 1)]
        };

        if (!HotkeyGesture.TryParse(next.HotkeyCapture, out _, out _) ||
            !HotkeyGesture.TryParse(next.HotkeyToggleLine, out _, out _))
        {
            MessageBox.Show("热键格式不对，例如 Ctrl+Alt+S。", "窗拍", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!_applyHotkeys(next))
        {
            MessageBox.Show("热键被其他程序占用了，换一个试试。", "窗拍", MessageBoxButton.OK, MessageBoxImage.Warning);
            _applyHotkeys(_settings);   // 回滚到旧热键
            return;
        }

        // 注册表写失败要当成整次保存失败：既不能留下"设置说开机自启、注册表却没有"的
        // 不一致状态，也要把热键回滚回去，让用户改完重试时一切从头来。
        if (!AutoStart.SetEnabled(next.LaunchAtLogin) ||
            AutoStart.IsEnabled() != next.LaunchAtLogin)
        {
            Log.Error($"开机自启设置未生效（enabled={next.LaunchAtLogin}）");
            MessageBox.Show("没能写入开机自启项，设置未保存。", "窗拍", MessageBoxButton.OK, MessageBoxImage.Warning);
            _applyHotkeys(_settings);                      // 回滚热键
            AutoStart.SetEnabled(_settings.LaunchAtLogin); // 注册表也回到旧状态
            LaunchAtLogin.IsChecked = _settings.LaunchAtLogin;
            return;
        }

        SettingsStore.Save(next, _path);
        DialogResult = true;
        Close();
    }
}

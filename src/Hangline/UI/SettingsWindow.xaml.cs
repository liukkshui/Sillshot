using System.Windows;
using System.Windows.Controls;
using Hangline.Core;
using Hangline.Diagnostics;
using Hangline.Startup;

namespace Hangline.UI;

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

    /// <summary>高度上限滑块的合法区间。上限 70 是实测出来的：再往上相框会压到绳带。</summary>
    private const int HeightLimitMin = 20;
    private const int HeightLimitMax = 70;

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

        // ---- 热键 ----
        CaptureKey.Text = settings.HotkeyCapture;
        ToggleKey.Text = settings.HotkeyToggleLine;
        ScrollKey.Text = settings.HotkeyScrollCapture;

        // ---- 行为 ----
        LaunchAtLogin.IsChecked = settings.LaunchAtLogin;
        AutoShowShot.IsChecked = settings.AutoShowOnScreenshot;
        AutoShowCopy.IsChecked = settings.AutoShowOnCopy;

        // 弹出停留时间：Slider 自己会把越界初值夹回 0.5~10，与 DwellTime.ClampSeconds 一致。
        DwellSlider.Value = DwellTime.ClampSeconds(settings.LineDwellSeconds);
        DwellSlider.ValueChanged += (_, _) => UpdateDwellLabel();
        UpdateDwellLabel();

        // ---- 队列 ----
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

        // ---- 便笺字体/字号/加粗/倾斜 ----
        FillNoteFonts(settings.NoteFontFamily);
        // Slider 自己会把越界的初值夹回范围内，与 PegLayout.NoteFontSize 的 9~16 一致。
        NoteFontSize.Value = settings.NoteFontSize;
        NoteFontSize.ValueChanged += (_, _) => UpdateNoteFontSizeLabel();
        UpdateNoteFontSizeLabel();
        NoteBoldBox.IsChecked = settings.NoteBold;
        NoteItalicBox.IsChecked = settings.NoteItalic;

        // ---- 外观 ----
        LineColor.SelectedIndex = IndexOf(settings.LineColorMode);
        UpdateLineColorHint();
        LineColor.SelectionChanged += (_, _) => UpdateLineColorHint();
        HeightLimit.Value = Math.Clamp(settings.HeightLimitPercent, HeightLimitMin, HeightLimitMax);
        HeightLimit.ValueChanged += (_, _) => UpdateHeightLimitLabel();
        UpdateHeightLimitLabel();
    }

    private static int IndexOf(string mode)
    {
        var normalized = LineColorModeValue.Normalize(mode);
        var index = Array.IndexOf(Modes, normalized);
        return index >= 0 ? index : 0;
    }

    /// <summary>
    /// 便笺字体下拉：内容是本机已装字体族。设置里写的字体若本机已卸载，
    /// 仍然把它插到列表首位并选中——用户不主动改就别在保存时悄悄换掉他的配置；
    /// 真正渲染时 PegOptions 会按已装列表回退到微软雅黑。
    /// </summary>
    private void FillNoteFonts(string preferred)
    {
        var installed = FontCatalog.Installed().ToList();
        if (!string.IsNullOrWhiteSpace(preferred) &&
            !installed.Any(name => string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase)))
        {
            installed.Insert(0, preferred);
        }

        NoteFont.ItemsSource = installed;
        var match = installed.FirstOrDefault(name =>
            string.Equals(name, preferred, StringComparison.OrdinalIgnoreCase));
        NoteFont.SelectedItem = match ?? installed.FirstOrDefault();
    }

    private void UpdateNoteFontSizeLabel()
    {
        var size = (int)NoteFontSize.Value;
        NoteFontSizeLabel.Text = $"便笺字号：{size}（9~16，越大字越多但越挤）";
    }

    /// <summary>滑块标签：同时给出百分比和换算后的 DIP，用户不用自己算。</summary>
    private void UpdateHeightLimitLabel()
    {
        var percent = (int)HeightLimit.Value;
        // 换算规则只在 PegLayout 定义一份，标签必须用它，否则标签和实际尺寸会漂移。
        HeightLimitLabel.Text = $"图片最大高度：{percent}%（≈{PegLayout.MaxFrameHeight(percent):0} DIP）";
    }

    /// <summary>弹出停留时间的标签：秒 + 换算后的毫秒，与引擎实际用的值一致。</summary>
    private void UpdateDwellLabel()
    {
        var seconds = DwellTime.ClampSeconds(DwellSlider.Value);
        // 毫秒数直接取自同一个纯函数，标签就不会和 LineWindow 的宽限期对不上。
        DwellLabel.Text = $"弹出停留时间：{seconds:0.0} 秒（{DwellTime.DwellMs(seconds)} ms）";
    }

    /// <summary>
    /// 一键恢复默认：只把滑块拨回默认值，**不自动保存**（保持"改完要点保存"的一致流程，
    /// 避免绕过 OnSave 里的热键/注册表校验与回滚）。
    /// </summary>
    private void OnResetDwell(object sender, RoutedEventArgs e) =>
        DwellSlider.Value = DwellTime.DefaultSeconds;

    private void UpdateLineColorHint()
    {
        var index = Math.Clamp(LineColor.SelectedIndex, 0, Hints.Length - 1);
        LineColorHint.Text = Hints[index];
    }

    private void OnSniffCapture(object sender, RoutedEventArgs e) => SniffInto(CaptureKey);

    private void OnSniffToggle(object sender, RoutedEventArgs e) => SniffInto(ToggleKey);

    private void OnSniffScroll(object sender, RoutedEventArgs e) => SniffInto(ScrollKey);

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

    /// <summary>把本窗控件读成一套新设置。字段顺序与 AppSettings 一致，免得漏项。</summary>
    private AppSettings BuildNext() => new()
    {
        HotkeyCapture = CaptureKey.Text.Trim(),
        HotkeyToggleLine = ToggleKey.Text.Trim(),
        // 长截图热键（v0.4.0）本窗没有输入框，必须显式沿用旧值：BuildNext 是 new() 逐项赋值，
        // 漏掉这一项会让每次「保存」把用户的自定义组合悄悄退回默认 Ctrl+Alt+L。
        HotkeyScrollCapture = ScrollKey.Text.Trim(),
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
        // 便笺样式与高度上限现在是本窗的控件，必须从控件读：继续继承旧值会让这些设置项形同虚设。
        HeightLimitPercent = Math.Clamp((int)HeightLimit.Value, HeightLimitMin, HeightLimitMax),
        NoteFontFamily = (NoteFont.SelectedItem as string) ?? _settings.NoteFontFamily,
        NoteFontSize = PegLayout.NoteFontSize((int)NoteFontSize.Value),
        NoteBold = NoteBoldBox.IsChecked == true,
        NoteItalic = NoteItalicBox.IsChecked == true,
        LineColorMode = Modes[Math.Clamp(LineColor.SelectedIndex, 0, Modes.Length - 1)],
        // 停留时间从滑块读：夹紧后再存，手改 JSON 写成越界值也不会落盘成怪数。
        LineDwellSeconds = DwellTime.ClampSeconds(DwellSlider.Value),
    };

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var next = BuildNext();

        // 四个失败分支共用一套回滚：热键、注册表都是**已经改过**的外部副作用，
        // 任何一个环节失败都得原样退回旧值，否则会出现「设置说 A、系统里是 B」的半截状态。
        // 校验失败分支之前没有任何副作用，Rollback 对它也是幂等的（重绑旧热键 = 没变），
        // 所以统一走这里，不必每个分支自己拼一套 —— 将来加新分支也不容易漏。
        if (!HotkeyGesture.TryParse(next.HotkeyCapture, out _, out _) ||
            !HotkeyGesture.TryParse(next.HotkeyToggleLine, out _, out _) ||
            !HotkeyGesture.TryParse(next.HotkeyScrollCapture, out _, out _))
        {
            Warn("热键格式不对，例如 Ctrl+Alt+S。");
            Rollback();
            return;
        }

        if (!_applyHotkeys(next))
        {
            Warn("热键被其他程序占用了，换一个试试。");
            Rollback();
            return;
        }

        // 注册表写失败要当成整次保存失败：既不能留下"设置说开机自启、注册表却没有"的
        // 不一致状态，也要把热键回滚回去，让用户改完重试时一切从头来。
        if (!AutoStart.SetEnabled(next.LaunchAtLogin) ||
            AutoStart.IsEnabled() != next.LaunchAtLogin)
        {
            Log.Error($"开机自启设置未生效（enabled={next.LaunchAtLogin}）");
            Warn("没能写入开机自启项，设置未保存。");
            Rollback();
            return;
        }

        SettingsStore.Save(next, _path);
        DialogResult = true;
        Close();
    }

    /// <summary>
    /// 整次保存失败：把已经产生的副作用（热键、注册表、界面勾选）全部退回旧设置。
    /// 只做"退回"，不弹提示（提示由调用方按具体原因给）。
    /// </summary>
    private void Rollback()
    {
        // 热键是进程内状态，重绑旧组合不会失败；真失败也只记日志，不能再往用户脸上弹窗。
        _applyHotkeys(_settings);

        // 注册表只在真的不一致时才写：SetEnabled 本身也可能失败，
        // 已经在正确状态上再写一遍纯属多余的失败面。
        if (AutoStart.IsEnabled() != _settings.LaunchAtLogin &&
            !AutoStart.SetEnabled(_settings.LaunchAtLogin))
        {
            Log.Error($"回滚开机自启失败（enabled={_settings.LaunchAtLogin}）");
        }
        LaunchAtLogin.IsChecked = _settings.LaunchAtLogin;
    }

    private static void Warn(string message) =>
        MessageBox.Show(message, "晾图", MessageBoxButton.OK, MessageBoxImage.Warning);
}

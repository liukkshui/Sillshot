using System.Windows;
using System.Windows.Input;
using Hangline.Core;
using Hangline.Diagnostics;

namespace Hangline.UI;

/// <summary>
/// 热键嗅探浮窗：用户点「嗅探」后弹出来抢焦点，一直听到拿到一个可用组合键为止。
///
/// 为什么是抢焦点的小窗口而不是全局键盘钩子：全局钩子要额外权限、要处理注入风险，
/// 而这里只需要用户主动点按钮之后那一小段时间里的按键，普通模态窗口足够。
/// 所以这里**刻意不加** <c>WS_EX_NOACTIVATE</c>（对比 CaptureOverlay：那个窗口靠激活拿 Esc）。
/// </summary>
public partial class HotkeySnifferWindow : Window
{
    /// <summary>可选的可用性校验（由调用方注入试注册探测）；返回 false 表示被别的程序占了。</summary>
    private readonly Func<string, bool>? _available;

    /// <summary>抓到的组合键文本；取消或直接关窗时为 null。</summary>
    public string? Result { get; private set; }

    /// <param name="available">
    /// 可选：组合键文本 → 是否可用。给了就当场校验，被占用时提示并继续听，
    /// 免得用户一路填回设置框、点保存才被拒。
    /// </param>
    public HotkeySnifferWindow(Func<string, bool>? available = null)
    {
        InitializeComponent();
        _available = available;
        PreviewKeyDown += OnPreviewKeyDown;
        // WindowStyle=None 的自定义窗口里没有默认可聚焦控件，焦点得自己按在 RootBox 上，
        // 否则键盘事件没有接收者，浮窗会「聋」。
        Loaded += (_, _) =>
        {
            Activate();
            RootBox.Focus();
            Keyboard.Focus(RootBox);
        };
    }

    /// <summary>模态显示并等一个组合键；用户按 Esc 或直接关窗都返回 null。</summary>
    public string? Pick()
    {
        Result = null;
        ShowDialog();
        return Result;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 先用 e.Key 判 Esc：Alt 组合下 e.Key 是 Key.System，Esc 本身不会落进 SystemKey 之外，
        // 两个都看一遍，顺便覆盖「按着 Alt 再按 Esc」这种取消方式。
        if (e.Key == Key.Escape || e.SystemKey == Key.Escape)
        {
            e.Handled = true;
            Result = null;
            Close();
            return;
        }

        // 关键坑：Alt 组合在 WPF 里 e.Key 恒为 Key.System，真主键藏在 e.SystemKey。
        // 直接把 e.Key 丢给 HotkeySniffer 会把 Ctrl+Alt+F5 嗅成 "System"
        // （KeyInterop 给 System 的虚拟键是 0，TryMake 判无效），Alt 组合永远抓不到。
        var key = HotkeySniffer.MainKey(e.Key, e.SystemKey);
        var text = HotkeySniffer.TryMake(Keyboard.Modifiers, key);

        if (text is null)
        {
            // 只有修饰键（Ctrl/Alt/Shift/Win 本身）或单个无修饰主键：提示无效，但继续听。
            Hint.Text = "组合无效：需含 Ctrl / Alt / Shift / Win 之一 + 一个主键";
            e.Handled = true;
            return;
        }

        if (_available is not null && !_available(text))
        {
            // 被别的程序占着：不当场关闭，让用户直接换一个。
            Hint.Text = $"「{text}」已被其他程序占用，换一个组合";
            e.Handled = true;
            return;
        }

        Result = text;
        e.Handled = true;
        Log.Debug($"热键嗅探结果：{text}");
        Close();
    }
}

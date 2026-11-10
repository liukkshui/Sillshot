using System.Drawing;
using System.Windows.Forms;
using Hangline.Diagnostics;
using Hangline.Interop;

namespace Hangline.Tray;

public sealed class TrayIcon : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly Icon _ownedIcon;

    public event Action? CaptureRequested;
    public event Action? ToggleLineRequested;
    public event Action? UndoRequested;
    public event Action? QuitRequested;

    /// <summary>菜单弹出时现问一次：撤销项能不能点以 store 的真实状态为准。</summary>
    public Func<bool>? CanUndo { get; set; }

    /// <summary>
    /// 「截图」/「显示/隐藏」的菜单文案默认带缺省快捷键；设置窗改了热键后由 App 注入当前
    /// 文本，让菜单提示与实际组合一致（不做完整订阅，够用即止）。
    /// </summary>
    public string? CaptureMenuText { get; set; }
    public string? ToggleLineMenuText { get; set; }

    private ToolStripMenuItem? _undoItem;

    public TrayIcon()
    {
        _ownedIcon = IconFactory.CreateTrayIcon();
        _icon = new NotifyIcon
        {
            Icon = _ownedIcon,
            Text = "晾图 Hangline",
            Visible = false,
            ContextMenuStrip = BuildMenu()
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) ToggleLineRequested?.Invoke();
        };
    }

    /// <summary>
    /// 让图标出现在通知区域。
    ///
    /// <c>NotifyIcon.Visible = true</c> 内部走 <c>Shell_NotifyIcon(NIM_ADD)</c>，而 WinForms
    /// **把返回值吞掉**：注册失败（例如当前会话没有可用的通知区域、explorer 重建中、
    /// 图标尺寸非法）时既不抛异常也不返回 false，只是"什么都没发生"。
    /// 所以这里用托盘图标最常见的探针——回读 Icon 句柄与 Visible 状态——并在失败时记日志，
    /// 让"托盘不显示"从玄学变成有据可查。
    /// </summary>
    public void Show()
    {
        try
        {
            _icon.Visible = true;
            _iconHandle = _icon.Icon?.Handle ?? IntPtr.Zero;

            DiagnoseIfInvisible();
        }
        catch (Exception ex)
        {
            // 连 Visible=true 都抛，说明构造阶段就有问题（句柄创建失败等）。
            Log.Error("托盘 Show() 抛异常", ex);
        }
    }

    /// <summary>已提交给 Shell 的图标句柄；为 0 表示当前没有有效图标。</summary>
    private IntPtr _iconHandle;

    /// <summary>
    /// 托盘不可见时的诊断。只在日志里留下判断依据，不改变行为。
    ///
    /// 会记录三件能在本机直接验证的事实：
    /// 1. 通知区域窗口是否还在（explorer 重启期间它是 0）；
    /// 2. 托盘里已注册的图标数（我们有没有可能被折叠）；
    /// 3. 图标句柄是否有效（Handle 为 0 说明 IconFactory 产出的 Icon 有问题）。
    /// </summary>
    private void DiagnoseIfInvisible()
    {
        if (NativeTrayProbe.TryDescribe(out var detail))
        {
            Log.Info($"托盘状态：{detail}");
        }
        else
        {
            Log.Info("托盘状态：探测失败（不影响运行）");
        }

        if (_iconHandle == IntPtr.Zero)
        {
            Log.Error("托盘图标句柄无效（IconFactory 产出的 Icon 为空），托盘不会显示");
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("截图  Ctrl+Alt+S", null, (_, _) => CaptureRequested?.Invoke());
        menu.Items.Add("显示/隐藏  Ctrl+Alt+T", null, (_, _) => ToggleLineRequested?.Invoke());
        _undoItem = new ToolStripMenuItem("撤销移除", null, (_, _) => UndoRequested?.Invoke());
        menu.Items.Add(_undoItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置…", null, (_, _) => OpenSettings?.Invoke());
        menu.Items.Add("退出", null, (_, _) => QuitRequested?.Invoke());
        menu.Opening += (_, _) =>
        {
            _undoItem!.Enabled = CanUndo?.Invoke() == true;
            // 每次弹出前按当前设置刷新标题：App 改过 CaptureMenuText / ToggleLineMenuText 即生效。
            if (!string.IsNullOrWhiteSpace(CaptureMenuText))
                ((ToolStripMenuItem)menu.Items[0]).Text = CaptureMenuText!;
            if (!string.IsNullOrWhiteSpace(ToggleLineMenuText))
                ((ToolStripMenuItem)menu.Items[1]).Text = ToggleLineMenuText!;
        };
        return menu;
    }

    public Action? OpenSettings { get; set; }

    private static Icon LoadIcon() => IconFactory.CreateTrayIcon();

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

using System.Drawing;
using System.Windows.Forms;
using Hangline.Diagnostics;

namespace Hangline.Tray;

public sealed class TrayIcon : IDisposable
{
    private readonly System.Windows.Forms.NotifyIcon _icon;
    private readonly Icon _ownedIcon;

    public event Action? CaptureRequested;
    public event Action? ToggleLineRequested;
    public event Action? QuitRequested;

    public TrayIcon()
    {
        _ownedIcon = LoadIcon();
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

    public void Show() => _icon.Visible = true;

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("截图  Ctrl+Alt+S", null, (_, _) => CaptureRequested?.Invoke());
        menu.Items.Add("显示/隐藏  Ctrl+Alt+T", null, (_, _) => ToggleLineRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("设置…", null, (_, _) => OpenSettings?.Invoke());
        menu.Items.Add("退出", null, (_, _) => QuitRequested?.Invoke());
        return menu;
    }

    public Action? OpenSettings { get; set; }

    private static Icon LoadIcon()
    {
        // 临时图标：用系统图标，M6 换成自绘 .ico
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

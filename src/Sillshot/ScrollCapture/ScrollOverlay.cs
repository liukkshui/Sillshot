namespace Sillshot.ScrollCapture;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Sillshot.Diagnostics;
using Sillshot.Interop;

/// <summary>
/// 长截图覆盖层（v0.4.0）。
///
/// 关键：**中间没有窗口**。画 4 个细长小窗贴在选区四边外，再加 1 个工具条小窗。
/// 中间物理上没有窗口，鼠标事件天然落到下层程序，不存在穿透失效的可能。
/// </summary>
public sealed class ScrollOverlay : IDisposable
{
    private const double Thickness = 2;

    private readonly List<Window> _borders = new();
    private Window? _toolbar;
    private TextBlock? _status;
    private TextBlock? _hint;
    private bool _disposed;

    public event Action? Confirmed;
    public event Action? Cancelled;
    public event Action? AutoRequested;

    public void Show(Int32Rect rectPx, double scale)
    {
        Close();
        if (!(scale > 0)) throw new ArgumentOutOfRangeException(nameof(scale));

        var left = rectPx.X / scale;
        var top = rectPx.Y / scale;
        var w = rectPx.Width / scale;
        var h = rectPx.Height / scale;

        AddBorder(left, top - Thickness, w, Thickness);
        AddBorder(left, top + h, w, Thickness);
        AddBorder(left - Thickness, top, Thickness, h);
        AddBorder(left + w, top, Thickness, h);

        var toolbarH = 64.0;
        var toolbarW = 440.0;
        var toolbarTop = top - Thickness - toolbarH - 6;
        if (toolbarTop < 0) toolbarTop = top + 8;
        var toolbarLeft = left + (w - toolbarW) / 2;
        if (toolbarLeft < 0) toolbarLeft = 0;

        BuildToolbar(toolbarLeft, toolbarTop, toolbarW, toolbarH);
    }

    private void AddBorder(double l, double t, double w, double h)
    {
        var win = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            IsHitTestVisible = false,
            Left = l, Top = t, Width = Math.Max(1, w), Height = Math.Max(1, h),
        };
        win.Content = new Border { Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0x30, 0x30)) };
        win.Loaded += (_, _) => ApplyToolWindow(win);
        win.Show();
        _borders.Add(win);
    }

    private void BuildToolbar(double l, double t, double w, double h)
    {
        _status = new TextBlock
        {
            Text = "已抓首帧…",
            Foreground = Brushes.White,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _hint = new TextBlock
        {
            Text = "A 一键到底 · Enter 完成 · Esc 取消",
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_status);
        stack.Children.Add(_hint);

        var panel = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xF0, 0x1C, 0x1C, 0x22)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8, 12, 8),
            Child = stack,
        };

        _toolbar = new Window
        {
            WindowStyle = WindowStyle.None,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = l, Top = t, Width = w, Height = h,
            Content = panel,
        };

        _toolbar.PreviewKeyDown += OnKeyDown;
        _toolbar.Loaded += (_, _) =>
        {
            ApplyToolWindow(_toolbar);
            _toolbar.Activate();
            _toolbar.Focus();
            Keyboard.Focus(_toolbar);
        };
        _toolbar.Show();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; Confirmed?.Invoke(); }
        else if (e.Key == Key.Escape) { e.Handled = true; Cancelled?.Invoke(); }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            AutoRequested?.Invoke();
        }
    }

    /// <summary>加 WS_EX_TOOLWINDOW（不进 Alt+Tab）。刻意不加 NOACTIVATE：工具条要收键盘。</summary>
    private static void ApplyToolWindow(Window win)
    {
        try
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero) return;
            var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            NativeMethods.SetWindowLongPtr(
                hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex | NativeMethods.WS_EX_TOOLWINDOW));
        }
        catch (Exception ex) { Log.Error("设置覆盖层扩展样式失败", ex); }
    }

    public void UpdateStatus(string text) { if (_status is not null) _status.Text = text; }

    public void UpdateHint(string text) { if (_hint is not null) _hint.Text = text; }

    public void Close()
    {
        foreach (var b in _borders) { try { b.Close(); } catch { } }
        _borders.Clear();
        if (_toolbar is not null) { try { _toolbar.Close(); } catch { } _toolbar = null; }
        _status = null;
        _hint = null;
    }

    public void Dispose() { if (_disposed) return; _disposed = true; Close(); }
}

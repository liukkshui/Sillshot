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
/// 关键设计：**中间没有窗口**。
/// 画 4 个细长小窗贴在选区的上、下、左、右外侧（各 2 DIP 粗），再加 1 个工具条小窗。
/// 因为中间物理上没有窗口，鼠标事件天然落到下层程序，**不存在穿透失败的可能**。
/// 比 WS_EX_TRANSPARENT（会让工具条一起失效）或 SetWindowRgn（与分层窗口组合不稳定）可靠得多。
/// </summary>
public sealed class ScrollOverlay : IDisposable
{
    /// <summary>边框厚度（DIP）。</summary>
    private const double BorderThickness = 2;

    private readonly List<Window> _borders = new();
    private Window? _toolbar;
    private TextBlock? _statusText;
    private TextBlock? _hintText;
    private bool _disposed;

    /// <summary>用户按 Enter（完成）。</summary>
    public event Action? Confirmed;

    /// <summary>用户按 Esc（取消）。</summary>
    public event Action? Cancelled;

    /// <summary>用户按 A（一键到底）。控制器接上自动滚动的最小版本，完整循环在 Task 7。</summary>
    public event Action? AutoRequested;

    /// <summary>在指定选区（物理像素矩形 + 所在屏缩放）上铺开覆盖层。</summary>
    public void Show(Int32Rect rectPx, double scale)
    {
        Close();

        if (!(scale > 0)) throw new ArgumentOutOfRangeException(nameof(scale));

        // 物理像素 → DIP
        var left = rectPx.X / scale;
        var top = rectPx.Y / scale;
        var w = rectPx.Width / scale;
        var h = rectPx.Height / scale;

        // 4 个边框窗：贴在选区外侧
        AddBorder(left, top - BorderThickness, w, BorderThickness);                       // 上
        AddBorder(left, top + h, w, BorderThickness);                                     // 下
        AddBorder(left - BorderThickness, top, BorderThickness, h);                       // 左
        AddBorder(left + w, top, BorderThickness, h);                                     // 右

        // 工具条：放在选区上方外侧；上方空间不足就放选区内侧顶部
        var toolbarH = 64.0;
        var toolbarW = 420.0;
        var toolbarTop = top - BorderThickness - toolbarH - 6;
        if (toolbarTop < 0) toolbarTop = top + 8;   // 上方没空间 → 放内侧顶部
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
            IsHitTestVisible = false,        // 边框本身不吃鼠标
            Left = l, Top = t, Width = Math.Max(1, w), Height = Math.Max(1, h),
        };
        win.Content = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0xE0, 0x30, 0x30)),
        };
        win.Loaded += (_, _) => ApplyToolWindowStyle(win);
        win.Show();
        _borders.Add(win);
    }

    private void BuildToolbar(double l, double t, double w, double h)
    {
        _statusText = new TextBlock
        {
            Text = "已抓首帧…",
            Foreground = Brushes.White,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        _hintText = new TextBlock
        {
            Text = "A 一键到底 · Enter 完成 · Esc 取消",
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(_statusText);
        stack.Children.Add(_hintText);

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

        // 键盘焦点由工具条持有：Enter/Esc/A 都在这里收。
        _toolbar.PreviewKeyDown += OnToolbarKeyDown;
        _toolbar.Loaded += (_, _) =>
        {
            ApplyToolWindowStyle(_toolbar);
            _toolbar.Activate();
            _toolbar.Focus();
            Keyboard.Focus(_toolbar);
        };
        _toolbar.Show();
    }

    private void OnToolbarKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; Confirmed?.Invoke(); }
        else if (e.Key == Key.Escape) { e.Handled = true; Cancelled?.Invoke(); }
        else if (e.Key == Key.A && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            AutoRequested?.Invoke();
        }
    }

    /// <summary>加 WS_EX_TOOLWINDOW（不进 Alt+Tab）。刻意不加 WS_EX_NOACTIVATE：工具条要收键盘。</summary>
    private static void ApplyToolWindowStyle(Window win)
    {
        try
        {
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd == IntPtr.Zero) return;
            var ex = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            NativeMethods.SetWindowLongPtr(
                hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(ex | NativeMethods.WS_EX_TOOLWINDOW));
        }
        catch (Exception ex)
        {
            Log.Error("设置覆盖层扩展样式失败", ex);
        }
    }

    /// <summary>更新工具条上的状态文字。</summary>
    public void UpdateStatus(string text)
    {
        if (_statusText is null) return;
        _statusText.Text = text;
    }

    /// <summary>更新工具条上的提示行（自动滚动提示等）。</summary>
    public void UpdateHint(string text)
    {
        if (_hintText is null) return;
        _hintText.Text = text;
    }

    public void Close()
    {
        foreach (var b in _borders)
        {
            try { b.Close(); } catch { }
        }
        _borders.Clear();

        if (_toolbar is not null)
        {
            try { _toolbar.Close(); } catch { }
            _toolbar = null;
        }
        _statusText = null;
        _hintText = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Close();
    }
}

using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Diagnostics;
using Hangline.Services;
using Microsoft.Win32;

namespace Hangline.Line;

/// <summary>
/// 挂在绳子上的一个相框。尺寸按图片比例缩进 200x162 的框里，不拉伸；
/// 顶部夹子（Clip）的中心就是绳子锚点，摆动绕它旋转。
/// 手势：单击复制、拖动拖出、双击打开、右键/长按菜单。
/// </summary>
public partial class PegView : UserControl
{
    // 相框 + 绳子 + 阴影全部要塞进 LineHeight 220：18(顶) + 162(相框) + 24(底) = 204，再加 Canvas.Top 14。
    public const double MaxFrameWidth = 200;
    public const double MaxFrameHeight = 162;
    public const double FrameTop = 18;
    public const double ClipTop = 5;
    public const double ClipHeight = 22;
    public const double ShadowSide = 12;
    public const double ShadowBottom = 24;

    private const int LongPressMilliseconds = 550;

    // 夹子/相框的明暗两套配色：深色桌面配亮色，浅色桌面配深色。
    private static readonly Brush PinnedClip = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xB1, 0x4E)));
    private static readonly Brush LightClip = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));
    private static readonly Brush DarkClip = Freeze(new SolidColorBrush(Color.FromRgb(0x2A, 0x2A, 0x2E)));

    // 中性灰夹子：深灰主体 + 浅灰描边。跟绳子一样用双色，任何背景上都有轮廓。
    private static readonly Brush GreyClip = Freeze(new SolidColorBrush(Color.FromRgb(0x6E, 0x6E, 0x74)));
    private static readonly Brush GreyClipEdge = Freeze(new SolidColorBrush(Color.FromRgb(0xE0, 0xE0, 0xE4)));

    // 内描边：白框配白描边，黑框配黑描边，否则浅色桌面上的白框没有轮廓。
    private static readonly Brush LightFrameBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush DarkFrameBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x33, 0x10, 0x10, 0x14)));
    private static readonly Brush LightFrameFill = Freeze(new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)));
    private static readonly Brush DarkFrameFill = Freeze(new SolidColorBrush(Color.FromArgb(0x14, 0x00, 0x00, 0x00)));
    private static readonly Brush GreyFrameBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 0xC8, 0xC8, 0xD0)));
    private static readonly Brush GreyFrameFill = Freeze(new SolidColorBrush(Color.FromArgb(0x18, 0x80, 0x80, 0x88)));

    private readonly Spring _sway = new(0) { Damping = 12, Stiffness = 90 };
    private readonly ShotStore _store;
    private readonly Guid _shotId;
    private readonly DispatcherTimer _longPress;
    private readonly bool _allowTempFiles;

    private Point _pressPoint;
    private bool _pressed;
    private bool _dragged;
    private bool _openOnPress;
    private bool _useLightForeground = true;
    private LineTone _tone = LineTone.Light;

    public Shot Shot { get; }

    /// <summary>由 LineWindow.LayoutPegs 写入的绳子锚点 X（DIP）。</summary>
    public double CenterX { get; set; }

    /// <summary>相框本体相对 PegView 的矩形；命中测试/拖拽都以它为准。</summary>
    public Rect FrameBounds => new((Width - Frame.Width) / 2, FrameTop, Frame.Width, Frame.Height);

    public double SwayAngle
    {
        get => Sway.Angle;
        set => Sway.Angle = value;
    }

    /// <summary>
    /// 相框与夹子的配色。Grey 用双色（深灰主体 + 浅灰描边），深浅背景都能看清。
    /// 由 LineWindow 在展开前决定，设置里也能固定成某一档。
    /// </summary>
    public LineTone Tone
    {
        get => _tone;
        set
        {
            _tone = value;
            _useLightForeground = value == LineTone.Light;
            // 不做"值没变就跳过"：相框是重建时新建的，视觉状态必须每次重刷。
            RefreshPinned();
        }
    }

    /// <summary>兼容旧调用点：true = 亮色，false = 暗色。</summary>
    public bool UseLightForeground
    {
        get => _useLightForeground;
        set => Tone = value ? LineTone.Light : LineTone.Dark;
    }

    public PegView(Shot shot, ShotStore store, bool allowTempFiles)
    {
        InitializeComponent();
        Shot = shot;
        _shotId = shot.Id;
        _store = store;
        _allowTempFiles = allowTempFiles;

        _longPress = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(LongPressMilliseconds)
        };
        _longPress.Tick += OnLongPressTick;

        Preview.Source = shot.Image;
        SizeLabel.Text = $"{shot.Image.PixelWidth}×{shot.Image.PixelHeight}";   // 尺寸标签 11px YaHei UI
        RefreshPinned();

        var (frameWidth, frameHeight) = Fit(shot.Image.PixelWidth, shot.Image.PixelHeight);
        Frame.Width = frameWidth;
        Frame.Height = frameHeight;
        Width = frameWidth + ShadowSide * 2;
        Height = FrameTop + frameHeight + ShadowBottom;

        // 旋转轴 = 夹子中心（绳子穿过的位置），否则摆动时夹子会从绳子上滑开。
        Body.RenderTransformOrigin = new Point(0.5, (ClipTop + ClipHeight / 2) / Height);
    }

    /// <summary>钉住状态被 store 原地改了：只换夹子颜色，相框/位置/摆动都不动。</summary>
    public void RefreshPinned()
    {
        if (Shot.Pinned)
        {
            ClipRing.Background = PinnedClip;
            ClipRing.BorderBrush = PinnedClip;
            ClipRing.BorderThickness = new Thickness(1);
            Frame.BorderBrush = PinnedClip;
            Frame.Background = _useLightForeground ? LightFrameFill : DarkFrameFill;
            return;
        }

        switch (_tone)
        {
            case LineTone.Grey:
                // 深灰主体 + 浅灰描边：浅背景靠描边、深背景靠主体，两边都有轮廓。
                ClipRing.Background = GreyClip;
                ClipRing.BorderBrush = GreyClipEdge;
                ClipRing.BorderThickness = new Thickness(1);
                Frame.BorderBrush = GreyFrameBrush;
                Frame.Background = GreyFrameFill;
                break;

            default:
                ClipRing.Background = _useLightForeground ? LightClip : DarkClip;
                ClipRing.BorderBrush = _useLightForeground ? LightFrameBrush : DarkFrameBrush;
                ClipRing.BorderThickness = new Thickness(1);
                Frame.BorderBrush = _useLightForeground ? LightFrameBrush : DarkFrameBrush;
                Frame.Background = _useLightForeground ? LightFrameFill : DarkFrameFill;
                break;
        }
    }

    // ---------------- 手势 ----------------

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        try
        {
            if (e.ClickCount >= 2)
            {
                // 双击不等松开：本次按下不再参与单击复制或拖拽。
                CancelPress();
                _openOnPress = true;
                OpenShot();
                e.Handled = true;
                return;
            }

            _openOnPress = false;
            _dragged = false;
            _pressPoint = e.GetPosition(this);
            _pressed = true;
            CaptureMouse();
            _longPress.Start();
        }
        catch (Exception ex)
        {
            Log.Error($"相框按下处理失败 shot={_shotId}", ex);
            CancelPress();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_pressed) return;

        try
        {
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                CancelPress();
                return;
            }

            var delta = e.GetPosition(this) - _pressPoint;

            // 拖动时的"惯性倾斜"：相框顺着移动方向歪一点，像被拖拽的惯性带偏。
            // 只在还没到拖出阈值前做——真开始拖出后鼠标会离开窗口，这里就没输入了。
            ApplyDragTilt(delta.X);

            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            _dragged = true;
            CancelPress();

            // 按下期间 store 可能已经把它淘汰：按 id 重新取，取不到就安静作罢。
            if (!TryResolveShot(out var shot)) return;
            ShotDragService.Drag(this, shot.Id, _store, allowTempFile: _allowTempFiles);
        }
        catch (Exception ex)
        {
            Log.Error($"拖出处理失败 shot={_shotId}", ex);
            CancelPress();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);

        try
        {
            var wasPressed = _pressed;
            var wasDragged = _dragged;
            var opened = _openOnPress;

            _pressed = false;
            _dragged = false;
            _openOnPress = false;
            _longPress.Stop();
            ClearDragTilt();
            ReleaseMouseCapture();

            if (!wasPressed || wasDragged || opened) return;
            CopyImage();
        }
        catch (Exception ex)
        {
            Log.Error($"单击复制处理失败 shot={_shotId}", ex);
        }
    }

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        CancelPress();
        ShowMenu();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _longPress.Stop();
        if (!_dragged) _pressed = false;
    }

    private void OnLongPressTick(object? sender, EventArgs e)
    {
        _longPress.Stop();
        if (!_pressed) return;

        // 长按 = 菜单：吃掉这次按下，松手时不能再复制或拖。
        _pressed = false;
        _dragged = true;
        ReleaseMouseCapture();
        ShowMenu();
    }

    private void CancelPress()
    {
        _longPress.Stop();
        _pressed = false;
        ClearDragTilt();
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    // ---------------- 菜单动作 ----------------

    private void CopyImage()
    {
        if (!TryResolveShot(out var shot)) return;

        if (!ClipboardService.TrySetImage(shot.Image, out var error))
        {
            Log.Error($"单击复制失败 shot={shot.Id}: {error}");
            return;
        }

        Log.Info($"单击复制成功 shot={shot.Id} {shot.Image.PixelWidth}x{shot.Image.PixelHeight}");
    }

    private void OpenShot()
    {
        if (!TryResolveShot(out var shot)) return;

        // 双击与右键菜单「打开」都走这里。「打开」用 shell 按文件路径调系统看图/默认编辑器，
        // 必须要一个物理文件；WriteTempFiles=false（设置里关了临时文件）时不落盘，
        // 就没有可打开的文件。统一在这里防住：不生文件、不崩，明确提示用户先去设置里启用。
        if (!_allowTempFiles)
        {
            Log.Info($"打开截图被跳过：WriteTempFiles=false shot={shot.Id}");
            var owner = Window.GetWindow(this);
            if (owner is null)
                MessageBox.Show("「打开」需要写入临时文件，请在设置里启用“临时文件”后再试。",
                    "晾图", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                MessageBox.Show(owner,
                    "「打开」需要写入临时文件，请在设置里启用“临时文件”后再试。",
                    "晾图", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var path = ShotDragService.WriteTemp(shot.Image);
            var process = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Log.Info($"打开截图 shot={shot.Id} path={path} 进程={process?.ProcessName ?? "(shell)"}");
        }
        catch (Exception ex)
        {
            Log.Error($"打开截图失败 shot={shot.Id}", ex);
        }
    }

    private void SaveAs()
    {
        if (!TryResolveShot(out var shot)) return;

        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存截图",
                Filter = "PNG 图片|*.png",
                DefaultExt = ".png",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = $"shot-{shot.CreatedAt:yyyyMMdd-HHmmss}.png"
            };

            var owner = Window.GetWindow(this);
            var accepted = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (accepted != true) return;

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(shot.Image));
            using var file = File.Create(dialog.FileName);
            encoder.Save(file);
            Log.Info($"另存为成功 shot={shot.Id} path={dialog.FileName}");
        }
        catch (Exception ex)
        {
            Log.Error($"另存为失败 shot={shot.Id}", ex);
        }
    }

    private void RemoveShot()
    {
        if (!TryResolveShot(out _)) return;

        _store.Remove(_shotId);
        Log.Info($"从菜单移除截图 shot={_shotId}，可撤销={_store.CanUndo}");
    }

    private void ShowMenu()
    {
        if (!TryResolveShot(out var shot)) return;

        try
        {
            var menu = new ContextMenu
            {
                PlacementTarget = this,
                Placement = PlacementMode.MousePoint
            };

            // 每次打开都按当前状态造一遍菜单：钉没钉住、还在不在架上都以 store 为准。
            var pinItem = new MenuItem { Header = shot.Pinned ? "取消钉住" : "钉住" };
            pinItem.Click += (_, _) => TogglePinned();

            var openItem = new MenuItem { Header = "打开" };
            openItem.Click += (_, _) => OpenShot();

            var saveItem = new MenuItem { Header = "另存为…" };
            saveItem.Click += (_, _) => SaveAs();

            var removeItem = new MenuItem { Header = "移除" };
            removeItem.Click += (_, _) => RemoveShot();

            menu.Items.Add(pinItem);
            menu.Items.Add(openItem);
            menu.Items.Add(saveItem);
            menu.Items.Add(new Separator());
            menu.Items.Add(removeItem);
            menu.IsOpen = true;
        }
        catch (Exception ex)
        {
            Log.Error($"打开截图菜单失败 shot={shot.Id}", ex);
        }
    }

    private void TogglePinned()
    {
        if (!TryResolveShot(out var shot)) return;

        // 先算目标值再写 store：SetPinned 会原地改 shot.Pinned，事后再取反就写反了。
        var target = !shot.Pinned;
        _store.SetPinned(shot.Id, target);
        Log.Info($"切换钉住 shot={shot.Id} pinned={target}");
    }

    /// <summary>
    /// 手势真正执行时再按 id 取一次：store 会淘汰/撤销，PegView 实例还会被复用，
    /// 只有 id 是稳定的。
    /// </summary>
    private bool TryResolveShot(out Shot shot)
    {
        var current = _store.Shots.FirstOrDefault(s => s.Id == _shotId);
        if (current is null)
        {
            shot = Shot;
            Log.Debug($"手势忽略：shot={_shotId} 已不在架上");
            return false;
        }

        shot = current;
        return true;
    }

    // ---------------- 动画/尺寸 ----------------

    /// <summary>按比例缩进最大相框；小图保持原尺寸（scale 上限 1），绝不放大或拉伸。</summary>
    private static (double Width, double Height) Fit(int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0) return (MaxFrameWidth, MaxFrameHeight);
        var scale = Math.Min(1.0, Math.Min(MaxFrameWidth / pixelWidth, MaxFrameHeight / pixelHeight));
        return (Math.Max(1, pixelWidth * scale), Math.Max(1, pixelHeight * scale));
    }

    /// <summary>新截图落下：从 -8° 回弹到 0°。</summary>
    public void PlayDrop()
    {
        _sway.JumpTo(-8);
        _sway.Target = 0;
        // 立刻把角度写进视觉：否则第一帧会先直着出现，再跳到 -8°。
        Sway.Angle = _sway.Value;
    }

    public void Nudge(double velocity) => _sway.Kick(velocity);

    /// <summary>推进一帧并把角度写进视觉；返回 true 表示已经停稳。</summary>
    public bool StepSway(double dt)
    {
        var settled = _sway.Step(dt);
        Sway.Angle = _sway.Value;
        UpdateShadowFromSway(_sway.Value);
        return settled;
    }

    /// <summary>
    /// 阴影跟着"摆动"走：相框往哪边荡，影子就朝反方向偏、并在荡得快时更糊。
    ///
    /// 这是廉价的拟物：真要做投影分离相位得渲染一个渐变，这里只调 DropShadowEffect 的
    /// Direction/ShadowDepth/BlurRadius，成本为零，视觉上足够让相框"离屏幕有距离"。
    /// 角度每度 ≈ 0.35 阴影位移、0.15 模糊增量，上限压住，免得大角度时糊成一团。
    /// </summary>
    private void UpdateShadowFromSway(double angle)
    {
        var magnitude = Math.Min(Math.Abs(angle), 12.0);

        // 影子方向：相框往左荡（angle<0）时影子偏右，反之偏左。
        FrameShadow.Direction = angle < 0 ? 270 + 12 * (magnitude / 12.0) : 270 - 12 * (magnitude / 12.0);
        FrameShadow.ShadowDepth = 6 + 3.5 * (magnitude / 12.0);
        FrameShadow.BlurRadius = 24 + 6 * (magnitude / 12.0);

        // 夹子影子变化小得多：它贴着绳子，几乎不动。
        ClipShadow.Opacity = 0.28 + 0.06 * (magnitude / 12.0);
    }

    /// <summary>
    /// 按压拖动时把相框顺着水平位移方向掰一点（最大 6°），松手/取消时弹回 0°。
    /// 这是"惯性"的廉价近似：不做真正的物理积分，只按位移量线性映射，
    /// 手感上足够让相框看起来像被拖着走而不是死贴着光标。
    /// </summary>
    private void ApplyDragTilt(double offsetX)
    {
        const double maxTiltDeg = 6.0;
        const double fullTiltAtPx = 40.0;

        var normalized = Math.Clamp(offsetX / fullTiltAtPx, -1.0, 1.0);
        var tilt = -normalized * maxTiltDeg;   // 往右拖 → 相框顺时针歪，像被右手拽
        Sway.Angle = tilt;
        UpdateShadowFromSway(tilt);
    }

    private void ClearDragTilt()
    {
        if (Sway.Angle == 0) return;
        _sway.JumpTo(0);
        Sway.Angle = 0;
        UpdateShadowFromSway(0);
    }

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}

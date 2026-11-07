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
using Hangline.Core.Physics;
using Hangline.Diagnostics;
using Hangline.Services;
using Microsoft.Win32;

namespace Hangline.Line;

/// <summary>
/// 挂在绳子上的一个相框。尺寸按图片比例缩进「200 宽 × 实例最大高度」的框里，不拉伸、不裁切；
/// 顶部夹子（Clip）的中心就是绳子锚点，摆动绕它旋转。
/// 手势：单击复制、拖动拖出、双击打开、右键/长按菜单。
/// </summary>
public partial class PegView : UserControl
{
    // 高度预算：18(顶) + MaxFrameHeight(相框) + 24(底)，Canvas.Top 再加 RopeVisual.AnchorY 的余量。
    // 相框高度上限现在是**实例值**（PegOptions.MaxFrameHeight，默认 40% → 88）：
    // 默认 18 + 88 + 24 = 130，比 LineHeight 220 宽松，悬垂/下拽都有余量。
    // 这里的式子与构造函数里的 Height 赋值必须一致——写死一个常数会让框变矮了、PegView 还按旧高度排，
    // 夹子与相框脱开、绳子穿不到框上。
    public const double MaxFrameWidth = 200;
    public const double FrameTop = 18;
    public const double ClipTop = 5;
    public const double ClipHeight = 22;
    public const double ShadowSide = 12;
    public const double ShadowBottom = 24;

    /// <summary>便笺（文本卡片）尺寸（DIP）：比原来的 200×162 小一圈，够放两行预览。</summary>
    public const double NoteWidth = 160;
    public const double NoteHeight = 120;

    /// <summary>
    /// 单实例相框高度的理论上限（DIP）：条子总高扣除顶部夹子区与底部阴影。
    /// 设置里高度百分比极端（接近 100%）时相框会长出条子总高，被窗口裁掉，
    /// 所以构造时把 <see cref="PegOptions.MaxFrameHeight"/> 夹到这里（默认 40% 远低于它）。
    /// </summary>
    public const double MaxFrameHeightBudget = PegLayout.LineHeight - FrameTop - ShadowBottom;   // 178

    private const int LongPressMilliseconds = 550;

    /// <summary>挂上时的起始摆角（弧度）。真实单摆用弧度。约 -15°——调小以免晃得太夸张。</summary>
    private const double DropStartRadians = -Math.PI / 12;

    /// <summary>条子呼出时给相框的轻微初始摆角（约 4.5°），只做"被带动的余韵"。</summary>
    /// <summary>呼出时的初始摆角（约 4.5°）。只做"被绳子带动"的余韵，不喧宾夺主。</summary>
    private const double RevealStartRadians = Math.PI / 40;

    /// <summary>
    /// 呼出时的初始角速度。只给角度会让相框单边回落到 0、看不出"晃"；
    /// 配一个角速度才有来回摆动的感觉。
    /// </summary>
    private const double RevealKickRadiansPerSec = 0.35;

    /// <summary>挂上时的初始角速度（弧度/秒），给摆动一点"被甩上去"的惯性。</summary>
    private const double DropKickRadiansPerSec = 0.75;

    /// <summary>摆动允许达到的最大角度（度）。region 留白按它算，改大要同步。</summary>
    public const double MaxSwayAngle = 30;

    /// <summary>往下拽的判定距离（DIP）：超过它才真的开始拖出。</summary>
    private const double PullReleaseDistance = 40;

    /// <summary>最多能往下拽多远（DIP）：再多也不继续下坠，免得相框飞走。</summary>
    private const double PullMaxDistance = 150;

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

    // 真实单摆：长度 1.3、阻尼 0.32（欠阻尼），挂上新图后真实来回晃好几下才停。
    // 起手再加一点角速度，让单摆有"被挂上时甩了一下"的惯性，而不是纯从静止回落。
    private readonly Pendulum _pendulum = new(-0.26, 0.6, 1.3, 0.30) { Gravity = 9.81 };

    // 往下拽的弹簧：独立于摆动。故意做软（刚性低、阻尼小），拉下去有"被重物坠着"的手感，
    // 松手回弹时也会稍微冲过原位再落回。
    private readonly Spring _pullSpring = new(0) { Damping = 11, Stiffness = 70 };

    /// <summary>摆动是否已停稳（LineWindow 的 ticker 靠它判断何时可以停）。</summary>
    private bool _settled = true;
    private readonly ShotStore _store;
    private readonly Guid _shotId;
    private readonly DispatcherTimer _longPress;
    private readonly bool _allowTempFiles;
    private readonly PegOptions _options;

    private Point _pressPoint;
    private bool _pressed;
    private bool _dragged;
    private bool _openOnPress;
    private bool _useLightForeground = true;
    private LineTone _tone = LineTone.Light;

    public Shot Shot { get; }

    /// <summary>由 LineWindow.LayoutPegs 写入的绳子锚点 X（DIP）。</summary>
    public double CenterX { get; set; }

    /// <summary>
    /// 滚动时新进视口的相框的入场横向偏移（DIP）。由 LineWindow 逐帧衰减到 0；
    /// 只作用于这个相框，绳子不受影响。
    /// </summary>
    public double EnterOffset { get; set; }

    /// <summary>相框本体相对 PegView 的矩形；命中测试/拖拽都以它为准。</summary>
    public Rect FrameBounds
    {
        get
        {
            // 文本便笺走 NoteFrame（Frame 折叠且未设尺寸）。返回其上沿与宽带，便于动画/命中一致。
            if (Shot.Kind == ShotKind.Text)
            {
                return new Rect((Width - NoteFrame.Width) / 2, FrameTop, NoteFrame.Width, NoteFrame.Height);
            }

            return new Rect((Width - Frame.Width) / 2, FrameTop, Frame.Width, Frame.Height);
        }
    }

    /// <summary>
    /// 动画中相框**可能**扫过的范围（DIP，PegView 局部坐标）。
    ///
    /// 条子用窗口 region 裁出可见区域，region 太紧会把甩出去的相框切掉一半。
    /// 放大摆动/下拽之后，必须按最坏情况留边：旋转到最大角度时相框角点甩出的距离，
    /// 加上最多能往下拽的距离，再加阴影扩散。LineWindow 用这个矩形算 region 留白。
    /// </summary>
    public Rect AnimationBounds
    {
        get
        {
            // 以夹子中心为轴旋转，最大摆角时相框四角扫出的包围盒。
            var rad = MaxSwayAngle * Math.PI / 180.0;
            var pivotX = Width / 2;
            var pivotY = ClipTop + ClipHeight / 2;

            // 相框相对支点的四个角，逐个旋转后取包围盒。
            var corners = new[]
            {
                new Point(FrameBounds.Left - pivotX, FrameBounds.Top - pivotY),
                new Point(FrameBounds.Right - pivotX, FrameBounds.Top - pivotY),
                new Point(FrameBounds.Left - pivotX, FrameBounds.Bottom - pivotY),
                new Point(FrameBounds.Right - pivotX, FrameBounds.Bottom - pivotY),
            };

            var minX = double.MaxValue;
            var maxX = double.MinValue;
            var minY = double.MaxValue;
            var maxY = double.MinValue;
            foreach (var c in corners)
            {
                var x = c.X * Math.Cos(rad) - c.Y * Math.Sin(rad);
                var y = c.X * Math.Sin(rad) + c.Y * Math.Cos(rad);
                minX = Math.Min(minX, x);
                maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y);
                maxY = Math.Max(maxY, y);
            }

            // 回到 PegView 坐标，并补上下拽与阴影扩散的余量。
            var shadowMargin = ShadowSide;
            return new Rect(
                pivotX + minX - shadowMargin,
                pivotY + minY - shadowMargin,
                (maxX - minX) + shadowMargin * 2,
                (maxY - minY) + shadowMargin * 2 + PullMaxDistance);
        }
    }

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

    public PegView(Shot shot, ShotStore store, bool allowTempFiles, PegOptions? options = null)
    {
        InitializeComponent();
        Shot = shot;
        _shotId = shot.Id;
        _store = store;
        _allowTempFiles = allowTempFiles;
        // 不传就按默认（88 高上限 + 11 号微软雅黑），保持旧调用点的行为语义。
        _options = options ?? PegOptions.Default;

        _longPress = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(LongPressMilliseconds)
        };
        _longPress.Tick += OnLongPressTick;

        // 文本便笺：换一张便笺卡片（胶带+黄底+截断文字），不走图片相框。
        if (shot.Kind == ShotKind.Text)
        {
            Frame.Visibility = Visibility.Collapsed;
            NoteFrame.Visibility = Visibility.Visible;

            // 便笺尺寸与字体全部来自设置：字号 11 比旧的 12 小一档，配上 160×120 的卡片，
            // 两行预览还能看清，又不会在屏顶占掉一大块。
            NoteFrame.Width = NoteWidth;
            NoteFrame.Height = NoteHeight;
            NoteText.Text = shot.Text ?? string.Empty;
            NoteText.FontFamily = new System.Windows.Media.FontFamily(_options.FontFamily);
            NoteText.FontSize = _options.FontSize;
            NoteText.FontWeight = _options.Bold ? FontWeights.Bold : FontWeights.Normal;
            NoteText.FontStyle = _options.Italic ? FontStyles.Italic : FontStyles.Normal;
            // 文字区最大高度 = 便笺高 - 顶部胶带 16 - 上下留白，超出就省略号截断（便笺不滚动）。
            NoteText.MaxHeight = NoteHeight - 16 - 8;
            Width = NoteWidth;
            // 与图片相框同一套高度预算：顶 18 + 便笺 120 + 底 24 = 162。
            Height = FrameTop + NoteHeight + ShadowBottom;

            // 夹子/便笺配色与图片相框同一套逻辑（明暗/灰设置一致）。
            RefreshPinned();

            // 旋转轴 = 夹子中心（绳子穿过的位置），否则摆动时夹子会从绳子上滑开。
            Body.RenderTransformOrigin = new Point(0.5, (ClipTop + ClipHeight / 2) / Height);
            return;
        }

        ApplyImageGeometry(shot.Image);
        RefreshPinned();
    }

    /// <summary>
    /// 按当前位图重算相框尺寸、裁剪矩形与旋转轴（v0.3.5）。
    /// 构造时调一次；「编辑标注」原地换图后也要再调一次，否则相框还按旧尺寸摆着。
    /// </summary>
    private void ApplyImageGeometry(BitmapSource image)
    {
        Preview.Source = image;
        SizeLabel.Text = $"{image.PixelWidth}×{image.PixelHeight}";   // 尺寸标签 11px YaHei UI

        var (frameWidth, frameHeight) = Fit(image.PixelWidth, image.PixelHeight);
        Frame.Width = frameWidth;
        Frame.Height = frameHeight;
        Width = frameWidth + ShadowSide * 2;
        // 高度预算随实例上限走：顶 18 + 实际相框高 + 底 24。相框比上限矮时 PegView 也一起矮，
        // 夹子/绳子锚点位置才跟得上（FrameTop 不变，所以夹子永远贴着相框顶）。
        Height = FrameTop + frameHeight + ShadowBottom;

        // 图片的圆角裁剪矩形必须按实际尺寸设。XAML 里 RectangleGeometry 的 Rect 默认 0×0，
        // 不设就整张图被裁没（相框变全透明）；设错了又会漏出方角顶在圆角边框上的白边。
        PreviewClip.Rect = new Rect(0, 0, frameWidth, frameHeight);

        // 旋转轴 = 夹子中心（绳子穿过的位置），否则摆动时夹子会从绳子上滑开。
        Body.RenderTransformOrigin = new Point(0.5, (ClipTop + ClipHeight / 2) / Height);
    }

    /// <summary>
    /// 钉住状态/配色变化：只换夹子颜色。
    ///
    /// 相框本体**不再有任何边框和底色**——那圈 1px 半透明白边会在 125% 缩放下
    /// 渲染成约 1.5px 的浅色线，横贯照片顶部，看起来像"一条高光带"。
    /// 圆角裁剪已经把四角收进框内，不需要描边来界定边缘。
    /// </summary>
    public void RefreshPinned()
    {
        // v0.3.5：原地换图后（编辑标注），store 里的 Shot.Image 已经变了，
        // 但本实例的 Preview.Source 还是旧的。这里顺手把位图与尺寸同步一遍——
        // 对便笺无意义（便笺没有位图），跳过。
        if (Shot.Kind == ShotKind.Image && Shot.Image is not null &&
            !ReferenceEquals(Preview.Source, Shot.Image))
        {
            ApplyImageGeometry(Shot.Image);
        }

        if (Shot.Pinned)
        {
            ClipRing.Background = PinnedClip;
            ClipRing.BorderBrush = PinnedClip;
            ClipRing.BorderThickness = new Thickness(1);
            return;
        }

        switch (_tone)
        {
            case LineTone.Grey:
                // 深灰主体 + 浅灰描边：浅背景靠描边、深背景靠主体，两边都有轮廓。
                ClipRing.Background = GreyClip;
                ClipRing.BorderBrush = GreyClipEdge;
                ClipRing.BorderThickness = new Thickness(1);
                break;

            default:
                ClipRing.Background = _useLightForeground ? LightClip : DarkClip;
                ClipRing.BorderBrush = _useLightForeground ? LightFrameBrush : DarkFrameBrush;
                ClipRing.BorderThickness = new Thickness(1);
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

            // 往下拽：鼠标往下拉，相框跟着下坠一段（最多 PullMaxDistance）。
            // 这是"物理拽动"——相框被绳子牵着往下沉，而不是硬跟光标。
            ApplyPull(delta.Y);

            // 拖动时的"惯性倾斜"：相框顺着移动方向歪一点，像被拖拽的惯性带偏。
            ApplyDragTilt(delta.X);

            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            {
                return;
            }

            // 只有"往下拽够远"才真的拖出。横向甩动或轻微抖动不触发，
            // 否则轻点一下相框就会飞出去——这是往下拽这个交互的关键。
            if (delta.Y < PullReleaseDistance &&
                Math.Abs(delta.X) < PullReleaseDistance)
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
            CopyOrCopyText();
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

    /// <summary>单击按条目类型分发：图片复制位图，文本复制文本。</summary>
    private void CopyOrCopyText()
    {
        if (Shot.Kind == ShotKind.Text) CopyText();
        else CopyImage();
    }

    /// <summary>单击复制位图回剪贴板。</summary>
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

    /// <summary>单击复制便笺文本回剪贴板。</summary>
    private void CopyText()
    {
        if (!TryResolveShot(out var shot)) return;
        var text = shot.Text ?? string.Empty;

        if (!ClipboardService.TrySetText(text, out var error))
        {
            Log.Error($"单击复制文本失败 shot={shot.Id}: {error}");
            return;
        }

        Log.Info($"单击复制文本成功 shot={shot.Id} 长度={text.Length}");
    }

    /// <summary>双击文本便笺：只读窗口显示全文（最小实现：MessageBox）。</summary>
    private void OpenReadOnlyText()
    {
        if (!TryResolveShot(out var shot)) return;

        try
        {
            var text = shot.Text ?? string.Empty;
            var owner = Window.GetWindow(this);
            if (owner is null)
                MessageBox.Show(text, "内容", MessageBoxButton.OK, MessageBoxImage.Information);
            else
                MessageBox.Show(owner, text, "内容", MessageBoxButton.OK, MessageBoxImage.Information);
            Log.Info($"展开便笺全文 shot={shot.Id} 长度={text.Length}");
        }
        catch (Exception ex)
        {
            Log.Error($"展开便笺失败 shot={shot.Id}", ex);
        }
    }

    private void OpenShot()
    {
        if (!TryResolveShot(out var shot)) return;

        // 文本便笺：双击展开读全文（最小实现用只读 MessageBox 显示）。
        if (shot.Kind == ShotKind.Text)
        {
            OpenReadOnlyText();
            return;
        }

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

        // 文本便笺：存成 UTF-8 .txt。
        if (shot.Kind == ShotKind.Text)
        {
            SaveAsText();
            return;
        }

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

    /// <summary>便笺另存为 UTF-8 .txt（无 BOM）。</summary>
    private void SaveAsText()
    {
        if (!TryResolveShot(out var shot)) return;

        try
        {
            var dialog = new SaveFileDialog
            {
                Title = "保存便笺",
                Filter = "文本文件|*.txt",
                DefaultExt = ".txt",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = $"note-{shot.CreatedAt:yyyyMMdd-HHmmss}.txt"
            };

            var owner = Window.GetWindow(this);
            var accepted = owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner);
            if (accepted != true) return;

            // 用 UTF8Encoding(false) = 无 BOM。WPF 里默认 Encoding.UTF8 带 BOM，
            // 拖到记事本第一行会出现零宽字符；显式去掉。
            var utf8NoBom = new System.Text.UTF8Encoding(false);
            File.WriteAllText(dialog.FileName, shot.Text ?? string.Empty, utf8NoBom);
            Log.Info($"另存为便笺成功 shot={shot.Id} path={dialog.FileName}");
        }
        catch (Exception ex)
        {
            Log.Error($"另存为便笺失败 shot={shot.Id}", ex);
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

            // v0.3.5：编辑标注。只对图片条目有意义（便笺没有位图可画）。
            if (shot.Kind == ShotKind.Image)
            {
                var editItem = new MenuItem { Header = "编辑标注…" };
                editItem.Click += (_, _) => EditAnnotations();
                menu.Items.Add(editItem);
                menu.Items.Add(new Separator());
            }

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

    /// <summary>
    /// 右键 →「编辑标注…」（v0.3.5）：把这张图送进全屏编辑器，
    /// 确认后用结果**原地替换**这张图（id / 队龄 / 钉住状态都不变）。
    ///
    /// 取消则什么都不做——原图保持原样。
    /// </summary>
    private void EditAnnotations()
    {
        if (!TryResolveShot(out var shot)) return;
        if (shot.Kind != ShotKind.Image || shot.Image is null) return;

        try
        {
            var edited = new Hangline.Editor.EditorOverlay(shot.Image).ShowForEdit();
            if (edited is null)
            {
                Log.Info($"编辑标注取消 shot={shot.Id}");
                return;
            }

            // 原地替换：编辑的是同一张图，不该在绳上多出第二张。
            if (_store.ReplaceImage(shot.Id, edited))
            {
                Log.Info($"编辑标注完成 shot={shot.Id} {edited.PixelWidth}x{edited.PixelHeight}");
            }
            else
            {
                Log.Error($"编辑标注后替换失败（图可能已被移走）shot={shot.Id}");
            }
        }
        catch (Exception ex)
        {
            Log.Error($"编辑标注失败 shot={shot.Id}", ex);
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

    /// <summary>
    /// 按比例缩进「最大宽度 × 实例最大高度」的框；小图保持原尺寸（scale 上限 1），绝不放大、
    /// 也不裁切（长宽比不变，整张图都在）。最大高度来自设置里的高度百分比。
    /// </summary>
    private (double Width, double Height) Fit(int pixelWidth, int pixelHeight)
    {
        var maxHeight = EffectiveMaxFrameHeight;
        if (pixelWidth <= 0 || pixelHeight <= 0) return (MaxFrameWidth, maxHeight);
        var scale = Math.Min(1.0, Math.Min(MaxFrameWidth / pixelWidth, maxHeight / pixelHeight));
        return (Math.Max(1, pixelWidth * scale), Math.Max(1, pixelHeight * scale));
    }

    /// <summary>
    /// 实到手的相框高度上限：设置里的值，再夹进条子高度预算（顶 18 + 底 24 之外的部分）。
    /// 百分比填到 90/100 时相框会长出条子总高、被窗口裁掉，这里兜底而不是让 UI 去截。
    /// </summary>
    private double EffectiveMaxFrameHeight =>
        Math.Clamp(_options.MaxFrameHeight, ShadowBottom + 1, MaxFrameHeightBudget);

    /// <summary>
    /// 新截图落下：像真衣服挂在绳上那样，来回晃几下再停。
    ///
    /// 用真实单摆凑出手感：
    /// - 起始摆角约 -24°（rad≈-0.42，够明显，让人看见"它被挂上去了"）
    /// - 再 Kkick 一点角速度（rad/s），抵消"从静止释放会先往一边走"的单调回落，
    ///   带上"被挂上时甩了一下"的惯性
    /// 目标平衡就是 0（绳在中间）。每帧由 LineWindow 的 ticker 推进，直到振幅进入静止阈值。
    /// </summary>
    public void PlayDrop()
    {
        _dragged = false;
        _pullSpring.JumpTo(0);
        Pull.Y = 0;

        // 起手给一个"被挂歪"的角度 + 一个小角速度，两个一起才有衣服那种惯性。
        _pendulum.SetState(-DropStartRadians, _pendulum.Omega + DropKickRadiansPerSec);

        // 立刻写进视觉：否则第一帧会先直着出现，再跳到起始角。
        Sway.Angle = _pendulum.Theta * 180 / Math.PI;
        UpdateShadowFromSway(_pendulum.Theta * 180 / Math.PI);
        _settled = false;
    }

    public void Nudge(double velocity) => _pendulum.Kick(velocity);

    /// <summary>
    /// 条子从屏顶滑下来时，让相框轻轻晃一下（方向由调用方交错给定）。
    /// 幅度很小（RevealStartRadians），只做"被绳子带动"的余韵，不喧宾夺主。
    /// </summary>
    public void PlayRevealSway(int direction)
    {
        _pendulum.SetState(direction * RevealStartRadians, direction * RevealKickRadiansPerSec);
        Sway.Angle = _pendulum.Theta * 180 / Math.PI;
        UpdateShadowFromSway(Sway.Angle);
        _settled = false;
        AnimationNeeded?.Invoke();
    }

    /// <summary>
    /// 立刻停在当前摆角归零、清掉角速度（不跑动画）。
    /// 条子收起时调用：那之后没人看它晃，继续积分只是白烧 CPU；
    /// 再次展开时由 PlayRevealSway 重新加载，所以不需要保留状态。
    /// </summary>
    public void FreezeSway()
    {
        _pendulum.SetState(0, 0);
        _pullSpring.JumpTo(0);
        Pull.Y = 0;
        Sway.Angle = 0;
        UpdateShadowFromSway(0);
        _settled = true;
    }

    /// <summary>
    /// 推进一帧：摆动（真实单摆）+ 下拽（弹簧）都算，再把值写进视觉。
    /// 返回 true 表示两个都已停稳（LineWindow 的 ticker 靠这个判断何时可以停）。
    /// </summary>
    public bool StepSway(double dt)
    {
        var swaySettled = _pendulum.Step(dt);
        var pullSettled = _pullSpring.Step(dt);

        // 滚动期抑制摆动（v0.3.2）：横向连续滚动时，相框的摆角如果照常积分，
        // 会和滚动位移叠加成"抖成一片"。滚动期间把摆角快衰减到 0，
        // 滚动停下后再自然恢复（_suppressSway 由 LineWindow 置位）。
        if (_suppressSway)
        {
            var theta = _pendulum.Theta * 0.80;
            var omega = _pendulum.Omega * 0.80;
            if (Math.Abs(theta) < 1e-4) theta = 0;
            if (Math.Abs(omega) < 1e-4) omega = 0;
            _pendulum.SetState(theta, omega);
        }

        Sway.Angle = _pendulum.Theta * 180 / Math.PI;
        Pull.Y = _pullSpring.Value;
        UpdateShadowFromSway(_pendulum.Theta * 180 / Math.PI);

        _settled = swaySettled && pullSettled && (!_suppressSway || _pendulum.Theta == 0);
        return _settled;
    }

    /// <summary>
    /// 滚动进行中时置 true：抑制相框摆动，避免横向位移与 pendulum 互相搅乱。
    /// 由 <see cref="LineWindow"/> 在滚动开始/停止时切换。
    /// </summary>
    public bool SuppressSway
    {
        get => _suppressSway;
        set
        {
            if (_suppressSway == value) return;
            _suppressSway = value;
            if (!value) RequestAnimation();   // 解除抑制后让 ticker 继续推进自然回摆
        }
    }

    private bool _suppressSway;

    /// <summary>摆动静止判定的只读快照，供 LineWindow 布局时参考。</summary>
    public bool IsSettled => _settled;

    /// <summary>
    /// 需要推进动画时通知宿主（LineWindow）启动 ticker。
    /// 拖动下拽/松手回弹发生在条子静止之后，此时 ticker 已停，没人推进弹簧；
    /// 没有这个回调，相框会卡在下坠位置不动。
    /// </summary>
    public event Action? AnimationNeeded;

    private void RequestAnimation()
    {
        _settled = false;
        AnimationNeeded?.Invoke();
    }

    /// <summary>
    /// 阴影跟着"摆动 + 下拽"走：
    /// - 摆动：相框往哪边荡，影子朝反方向偏、越荡越糊
    /// - 下拽：越往下沉，影子越散、越淡（像离桌面越来越远）
    ///
    /// 真做投影分离相位得渲染渐变，这里只调 DropShadowEffect 的三个参数，
    /// 成本为零，视觉上足够让相框"离屏幕有距离"。
    /// </summary>
    private void UpdateShadowFromSway(double angle)
    {
        var ratio = Math.Clamp(Math.Abs(angle) / MaxSwayAngle, 0.0, 1.0);
        var pullRatio = Math.Clamp(_pullSpring.Value / PullMaxDistance, 0.0, 1.0);

        // 影子方向：相框往左荡（angle<0）时影子偏右，反之偏左。偏摆幅度拉大到 22°。
        FrameShadow.Direction = angle < 0 ? 270 + 22 * ratio : 270 - 22 * ratio;

        // 深度/模糊/浓度：摆动是主项，下拽再叠一层"沉下去"的感觉。
        FrameShadow.ShadowDepth = 5 + 16 * ratio + 8 * pullRatio;
        FrameShadow.BlurRadius = 22 + 26 * ratio + 18 * pullRatio;
        FrameShadow.Opacity = 0.42 + 0.18 * ratio - 0.20 * pullRatio;

        // 便笺也要同步阴影：文本模式下相框 Collapsed，只有 NoteFrame 可见，否则便笺没有
        // 摆动/下拽的投影，看着像贴在屏幕上的纸片而不是挂在绳上的便笺。
        NoteShadow.Direction = FrameShadow.Direction;
        NoteShadow.ShadowDepth = FrameShadow.ShadowDepth;
        NoteShadow.BlurRadius = FrameShadow.BlurRadius;
        NoteShadow.Opacity = FrameShadow.Opacity;

        // 夹子影子也放大一点，否则相框影子很重、夹子却很轻，看着不配套。
        ClipShadow.Opacity = 0.30 + 0.14 * ratio;
        ClipShadow.BlurRadius = 6 + 5 * ratio;
    }

    /// <summary>
    /// 往下拽：鼠标下移 → 相框跟着下沉，但有上限、有滞后感。
    ///
    /// 只跟向下（deltaY &gt; 0）；往上推不动它，因为衣服挂绳上不会被往上顶。
    /// 下坠量按 0.55 折算：光标走 100px、相框沉 55px，比硬跟更有"被绳子牵住"的感觉。
    /// </summary>
    private void ApplyPull(double offsetY)
    {
        if (offsetY <= 0)
        {
            // 往上/没动：让弹簧把相框拉回绳子位置
            _pullSpring.Target = 0;
            return;
        }

        // 跟得更实（0.78）：原来 0.55 太"粘"，看不出是在被拽。
        var target = Math.Min(offsetY * 0.78, PullMaxDistance);
        _pullSpring.Target = target;
        RequestAnimation();
    }

    /// <summary>
    /// 按压拖动时把相框顺着水平位移方向掰一点（最大 8°），松手/取消时弹回。
    /// 配合下拽一起用：往下拽时相框略微前倾，像被手指捏着往下拉。
    /// </summary>
    private void ApplyDragTilt(double offsetX)
    {
        const double maxTiltDeg = 8.0;
        const double fullTiltAtPx = 40.0;

        var normalized = Math.Clamp(offsetX / fullTiltAtPx, -1.0, 1.0);
        Sway.Angle = -normalized * maxTiltDeg;   // 往右拖 → 相框顺时针歪
        UpdateShadowFromSway(Sway.Angle);
    }

    /// <summary>松手/取消：下拽交给弹簧回弹，不是瞬间归位（摆动是真实单摆，自身会回到平衡 0）。</summary>
    private void ReleasePullAndTilt()
    {
        _pullSpring.Target = 0;
        RequestAnimation();
    }

    private void ClearDragTilt() => ReleasePullAndTilt();

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}

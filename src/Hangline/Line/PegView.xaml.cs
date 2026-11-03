using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hangline.Core;

namespace Hangline.Line;

/// <summary>
/// 挂在绳子上的一个相框。尺寸按图片比例缩进 200x162 的框里，不拉伸；
/// 顶部夹子（Clip）的中心就是绳子锚点，摆动绕它旋转。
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

    private static readonly Brush PinnedClip = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xB1, 0x4E)));
    private static readonly Brush NormalClip = Freeze(new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2)));

    private readonly Spring _sway = new(0) { Damping = 12, Stiffness = 90 };

    public Shot Shot { get; }

    /// <summary>由 LineWindow.LayoutPegs 写入的绳子锚点 X（DIP）。</summary>
    public double CenterX { get; set; }

    /// <summary>相框本体相对 PegView 的矩形；命中测试/任务 9 的拖拽都以它为准。</summary>
    public Rect FrameBounds => new((Width - Frame.Width) / 2, FrameTop, Frame.Width, Frame.Height);

    public double SwayAngle
    {
        get => Sway.Angle;
        set => Sway.Angle = value;
    }

    public PegView(Shot shot)
    {
        InitializeComponent();
        Shot = shot;
        Preview.Source = shot.Image;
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
        ClipRing.Background = Shot.Pinned ? PinnedClip : NormalClip;
    }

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
        return settled;
    }

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}

namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Hangline.Core;

/// <summary>
/// 画笔高亮（v0.4.1 Task 11，补齐 Task 5 留下的第三种高亮）。
///
/// 语义与 <see cref="SpotlightAnnotation"/> **同一条**：**轨迹带覆盖的区域保持明亮，
/// 其余压暗**——不是给轨迹涂一层半透明色。区别只在「洞」的形状：
/// 聚光灯的洞是矩形/椭圆，画笔高亮的洞是一条**带**（轨迹 + 笔刷半径）。
///
/// 实现选型 = 简报的 **(b) 像素级**（见 <see cref="PenHighlightMask.DimOutsideBand"/>）：
/// 压暗时跳过带内像素，等价于"先整图压暗、再把带内像素原样保留"，但少一遍拷贝。
/// 理由（Core 里也写了）：
/// 1. 几何挖洞要 300+ 个子几何（一条长轨迹的块数），拖动重绘时明显卡；
/// 2. 块边缘是 9px 阶梯，亮区会比笔刷宽最多一个块（实测半径 10 时 7px 外也算亮）；
/// 3. 像素法是逐像素 0/1 判定，**边界干净且能给出字节级证据**（带内 255 / 带外 91）。
///
/// ⚠ 与 <see cref="MosaicAnnotation"/> 一样，**像素处理在烘焙阶段由
/// <see cref="AnnotationRenderer"/> 做**（它才拿得到原图）。<see cref="Draw"/> 是空实现，
/// 本类只负责预览与覆盖面。
///
///
/// 预览的取舍：**不画暗幕**。
/// 想在预览里真压暗就得知道"图在画布上的显示矩形"——本类的构造参数里没有它
/// （<see cref="SpotlightAnnotation"/> 之所以有，是因为它的洞就是在外框里挖的，
/// 外框只能由原图尺寸决定）。用 `layer` 的布局尺寸反推在未布局时是 0/NaN，
/// 用固定大魔数会画到图外（Task 5 的简报明确标过这个 ⚠）。
/// 所以预览沿用画笔擦除 / 画笔滤镜的既有做法：**画一条半透明的亮色宽带**，
/// 提示"这条带会保持明亮"，松手后再像素级兑现。用户能清楚看到自己涂到哪。
/// </summary>
public sealed class PenHighlightAnnotation : Annotation
{
    /// <summary>
    /// 预览提示色（半透明**暖白**）。与擦除的青、滤镜的淡紫、马赛克的灰都不同：
    /// 它表示"这里会**变亮**"，而不是"这里会被处理掉"。
    /// </summary>
    internal static readonly Color HintColor = Color.FromArgb(0x77, 0xFF, 0xF2, 0xC4);

    private readonly IReadOnlyList<Vec2> _path;
    private readonly double _radius;
    private readonly int _blockSize;
    private readonly Color _dim;
    private readonly double _opacity;

    public PenHighlightAnnotation(
        IReadOnlyList<Vec2> path, double radius, Color dim, double opacity,
        int blockSize = 9)
    {
        // 轨迹为空时整条标注毫无意义（Bounds 为空、像素阶段什么都不做），
        // 但也不该抛——上层可能传空列表，安全退化成"什么都不画"。
        _path = path ?? Array.Empty<Vec2>();
        _radius = double.IsNaN(radius) ? 0.0 : Math.Max(0.0, radius);
        _blockSize = Math.Max(2, blockSize);       // 与 MosaicBlock 的既有夹取一致
        _dim = dim;
        _opacity = SpotlightMask.ClampOpacity(opacity);
    }

    /// <summary>
    /// 覆盖矩形 = 轨迹包围盒外扩笔刷半径（**精确值，不是块网格**）。
    ///
    /// 为什么不直接用 <c>MosaicBrush.ComputeTiles</c> 的 <c>Bounds</c>
    /// （像 <see cref="MosaicAnnotation"/> 那样）：那个包围盒会被**取整到 9px 块网格**，
    /// 于是 <c>Bounds</c> 会比真实覆盖范围宽出最多 9px，让
    /// <c>PushIfMeaningful</c> 的"太小就丢弃"判据跟着变松。
    /// 块网格是像素阶段的实现细节，不该泄漏到几何语义里。
    /// </summary>
    public override Rect Bounds
    {
        get
        {
            if (_path.Count == 0) return Rect.Empty;

            var minX = double.MaxValue;
            var minY = double.MaxValue;
            var maxX = double.MinValue;
            var maxY = double.MinValue;

            foreach (var p in _path)
            {
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) continue;
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
            }

            // 全是 NaN 点：与空轨迹同义（没有可覆盖的东西）。
            if (minX == double.MaxValue) return Rect.Empty;

            // 外扩笔刷半径（带是轨迹两侧各 r），保底 1 像素避免零面积矩形。
            return new Rect(
                minX - _radius, minY - _radius,
                Math.Max(1, maxX - minX + _radius * 2),
                Math.Max(1, maxY - minY + _radius * 2));
        }
    }

    /// <summary>涂抹轨迹（原图像素坐标）。</summary>
    public IReadOnlyList<Vec2> Path => _path;

    /// <summary>笔刷半径（像素）。</summary>
    public double Radius => _radius;

    /// <summary>块大小（像素）。与涂抹式马赛克一致（9）。</summary>
    public int BlockSize => _blockSize;

    /// <summary>暗幕颜色。</summary>
    public Color Dim => _dim;

    /// <summary>暗度（0..1，构造时已夹取）。</summary>
    public double Opacity => _opacity;

    /// <summary>
    /// 预览：沿轨迹画一条**带宽 = 2×半径**的半透明亮色折线（圆头），
    /// 提示"这条带会保持明亮、其余会被压暗"。
    ///
    /// 画的是**真实的带**（线宽就是 2r），不是块——块与带在边缘相差最多 9px，
    /// 画块会让用户看到"预览比成图宽一圈"。
    ///
    /// 单点轨迹也画（退化成一个圆盘），否则用户按下鼠标第一下没有任何反馈。
    /// </summary>
    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // NaN / 0 / 负数的 scale 会造出 NaN 线宽，直接让 WPF 抛。
        if (!(s > 0)) return;
        if (_path.Count == 0) return;
        if (!(_radius > 0)) return;

        var thickness = Math.Max(1.5, 2 * _radius * s);
        var brush = new SolidColorBrush(HintColor);

        if (_path.Count == 1)
        {
            // 单点：一个圆盘。用 Ellipse 而不是"长度为 0 的 Polyline"——
            // WPF 对零长折线在圆头下是否画出圆盘没有明确保证，显式画椭圆更可靠。
            var d = thickness;
            var disc = new System.Windows.Shapes.Ellipse
            {
                Width = d,
                Height = d,
                Fill = brush,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(disc, ox + _path[0].X * s - d / 2);
            Canvas.SetTop(disc, oy + _path[0].Y * s - d / 2);
            layer.Children.Add(disc);
            return;
        }

        var poly = new System.Windows.Shapes.Polyline
        {
            Stroke = brush,
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in _path)
        {
            poly.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        }
        layer.Children.Add(poly);
    }

    /// <summary>
    /// 烘焙阶段的像素处理由 <see cref="AnnotationRenderer"/> 统一做（它拿得到原图）。
    /// 显式留空比不重写更清楚。
    /// </summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // 空实现：见 AnnotationRenderer.Bake 的「画笔高亮」像素阶段。
    }

    /// <summary>
    /// 把「带以外的像素压暗」。**由 <see cref="AnnotationRenderer"/> 调用**，
    /// 因为它才持有原图像素。
    ///
    /// 做成实例方法（而不是让 Renderer 去拆字段），是为了让"这个标注如何影响像素"
    /// 留在标注自己身上——与 <see cref="MosaicAnnotation.Path"/> 等属性同理，
    /// 只是这次暴露的是行为而不是数据。
    ///
    /// 返回被压暗的像素数（探针用）。
    /// </summary>
    public int ApplyToPixels(byte[] pixels, int width, int height) =>
        PenHighlightMask.DimOutsideBand(
            pixels, width, height, _path, _radius, _blockSize,
            _dim.B, _dim.G, _dim.R, _opacity);

    /// <summary>
    /// 平移轨迹 <c>_path</c> 的每个点，返回新实例。
    /// 笔刷半径、块大小、暗幕色、不透明度全部保留（不透明度再进一次 Clamp 是幂等的）。
    /// </summary>
    public override Annotation Translate(double dx, double dy)
    {
        var moved = new Vec2[_path.Count];
        for (var i = 0; i < _path.Count; i++)
        {
            moved[i] = new Vec2(_path[i].X + dx, _path[i].Y + dy);
        }
        return new PenHighlightAnnotation(
            moved, _radius, _dim, _opacity, _blockSize);
    }
}

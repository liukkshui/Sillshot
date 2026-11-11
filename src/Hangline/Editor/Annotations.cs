namespace Hangline.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Hangline.Core;

/// <summary>
/// 一条标注指令（v0.3.2 微信风格）。坐标一律是**原图像素坐标**，
/// 渲染时按图片在画布上的显示矩形与缩放换算。
 ///
/// 之所以用指令对象而不是直接画到图上：撤销/重做只要移动指令栈，
/// 确认时再统一烘焙，逻辑最简单且可逆。
/// </summary>
public abstract class Annotation
{
    /// <summary>该标注覆盖的像素矩形（判断"太小的误点"、以及烘焙范围用）。</summary>
    public abstract Rect Bounds { get; }

    /// <summary>画到画布上（原点 + 缩放把原图坐标换算到画布坐标）。</summary>
    public abstract void Render(Canvas layer, double originX, double originY, double scale);

    /// <summary>
    /// 烘焙时画到 DrawingContext（坐标为原图像素）。
    ///
    /// <paramref name="imageBounds"/> 是整张原图在**原图像素坐标**下的矩形
    /// <c>(0, 0, PixelWidth, PixelHeight)</c>。多数标注（线、形状、文字、序号）用不到它，
    /// 但「压暗整图、区域内挖洞」这类标注（高亮 / 聚光灯）必须知道图像边界——
    /// 否则只能猜一个足够大的固定画布，画到图外就看不见，或者不小心压到图外。
    /// </summary>
    public abstract void Draw(DrawingContext dc, Rect imageBounds);

    /// <summary>
    /// 返回一个平移后的**新实例**，原实例保持不变（v0.5.0 阶段二）。
    ///
    /// 为什么是"返回新实例"而不是"改自己"：撤销栈是纯追加模型，
    /// 一次拖动要作为**一步**撤销记录。不可变 + <see cref="UndoStack{T}.Replace"/>
    /// 能做到「拖动松手 = 一次替换 = 一步撤销」，拖动过程中的中间态只走预览层，不进栈。
    /// 如果改成可变对象，撤销栈就得引入事务/批量语义，复杂度高得多且容易出隐藏 bug。
    ///
    /// 默认实现返回自身（不支持移动的标注不重写也能编译），
    /// 但所有可被 Select 选中的标注都**必须**重写，否则拖动时看起来"没动"。
    /// 测试 <c>TranslateCoverageTests</c> 会用反射强制这一点。
    /// </summary>
    /// <param name="dx">X 方向位移（原图像素）。</param>
    /// <param name="dy">Y 方向位移（原图像素）。</param>
    public virtual Annotation Translate(double dx, double dy) => this;

    protected static Brush BrushOf(Color c) => new SolidColorBrush(c);
}

/// <summary>圆角矩形描边。</summary>
public sealed class RectAnnotation : Annotation
{
    private readonly Rect _rect;
    private readonly double _radius;
    private readonly Color _color;

    /// <summary>
    /// 默认圆角半径。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasRectangleShapeStyle::cornerRadii</c> 默认 <c>{6,6,6,6}</c>（旧值 8 是错的）。
    /// 取 <see cref="CornerRadii.Default"/> 的四角共同值，保持与 Phase 1 新结构单一真相。
    ///
    /// 注意：默认参数值必须是编译期常量，所以构造函数不能直接写 <c>= DefaultRadius</c>，
    /// 用 <see cref="DefaultRadiusConstant"/> 字面量 + 运行时断言与上值保持一致。
    /// </summary>
    public static readonly double DefaultRadius = CornerRadii.Default.TopLeft;

    /// <summary>与 <see cref="DefaultRadius"/> 同值的编译期常量（默认参数用）。</summary>
    private const double DefaultRadiusConstant = 6.0;

    public RectAnnotation(Rect rect, Color color, double radius = DefaultRadiusConstant)
    {
        _rect = rect;
        _color = color;
        _radius = Math.Max(0, radius);
    }

    public override Rect Bounds => _rect;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        var r = new Rectangle
        {
            Width = _rect.Width * s,
            Height = _rect.Height * s,
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, 3 * s),
            RadiusX = _radius * s,
            RadiusY = _radius * s,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(r, ox + _rect.X * s);
        Canvas.SetTop(r, oy + _rect.Y * s);
        layer.Children.Add(r);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        dc.DrawRoundedRectangle(null,
            new Pen(BrushOf(_color), 3), _rect, _radius, _radius);
    }

    /// <summary>平移 <c>_rect</c> 的 X/Y（宽高、圆角半径与颜色不变），返回新实例。</summary>
    public override Annotation Translate(double dx, double dy) =>
        new RectAnnotation(
            new Rect(_rect.X + dx, _rect.Y + dy, _rect.Width, _rect.Height),
            _color, _radius);
}

/// <summary>
/// 箭头：从起点指向终点，头型由 Core 的 <see cref="ArrowheadGeometry"/> 算（v0.4.1 Task 11）。
///
/// 支持 8 种头型（含"无头（直线）"；其余枚举占位退化成三角）与 3 种线型。
/// 线型只作用于**主轴**：头本身永远实线（照 Snow Shot——虚线的头看起来像掉漆）。
///
/// ⚠ **与 v0.3.2 的外观差异（刻意修正，不是回退）**：主轴终点退到「肩点」
/// `to - dir*minSize`，不再画到尖端。老实现把线一直画到尖端，短线宽 3 的线会从
/// 三角头里穿出去一小截，在空心三角上尤其明显（能看到线在头的内部）。
/// 默认参数下的缩短量 = 头长（三角类默认 16px），见报告里的实测值。
/// </summary>
public sealed class ArrowAnnotation : Annotation
{
    private readonly Point _from;
    private readonly Point _to;
    private readonly Color _color;
    private readonly ArrowheadKind _head;
    private readonly StrokeStyle _style;
    private readonly Color _outlineColor;
    private readonly double _outlineWidth;

    /// <summary>
    /// 头型默认尺寸（像素）。**16 = 既有硬编码值**（`headLength: 16`），
    /// 同时也正好是 <c>BaseSize(25) * 0.64</c>，所以新路径的默认头长与老路径一致。
    /// </summary>
    private const double HeadSize = 16;

    /// <summary>
    /// 箭头轮廓颜色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasShapeStyle::arrowOutlineColor</c> 默认 <c>#FFCCC7</c>。
    /// 配合 <see cref="DefaultOutlineWidth"/> = 0，<b>默认不绘制</b>轮廓
    /// （源码默认就是 0 宽），所以默认外观不变。
    /// </summary>
    public static readonly Color DefaultOutlineColor = Color.FromRgb(0xFF, 0xCC, 0xC7);

    /// <summary>
    /// 箭头轮廓宽度。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasShapeStyle::arrowOutlineWidth</c> 默认 0.0（= 不画轮廓）。
    /// </summary>
    public const double DefaultOutlineWidth = 0.0;

    /// <summary>
    /// 既有的三参调用保持可用：头型默认三角、线型默认实线。
    /// 也就是说**既有调用点的外观只受「主轴缩到肩点」这一处影响**。
    ///
    /// v0.5.0 追加两个可选参数（<paramref name="outlineColor"/> /
    /// <paramref name="outlineWidth"/>），默认值即源码默认（0 宽 = 不画轮廓），
    /// 所以既有调用点外观不变。
    /// </summary>
    public ArrowAnnotation(
        Point from, Point to, Color color,
        ArrowheadKind head = ArrowheadKind.Arrow,
        StrokeStyle style = StrokeStyle.Solid,
        Color? outlineColor = null,
        double outlineWidth = DefaultOutlineWidth)
    {
        _from = from;
        _to = to;
        _color = color;
        _head = head;
        _style = style;
        _outlineColor = outlineColor ?? DefaultOutlineColor;
        // 负数/NaN 一律当 0（不画）：轮廓宽度没有"负宽"语义。
        _outlineWidth = double.IsNaN(outlineWidth) ? 0 : Math.Max(0, outlineWidth);
    }

    /// <summary>轮廓颜色（供验证读取）。</summary>
    public Color OutlineColor => _outlineColor;

    /// <summary>轮廓宽度（供验证读取；0 = 不画轮廓）。</summary>
    public double OutlineWidth => _outlineWidth;

    /// <summary>当前头型（供验证读取）。</summary>
    public ArrowheadKind Head => _head;

    /// <summary>当前线型（供验证读取）。</summary>
    public StrokeStyle Style => _style;

    /// <summary>
    /// 覆盖矩形 = **两端点的包围盒**（与 v0.3.2 逐字一致）。
    ///
    /// ⚠ 刻意**不**外扩到头型尺寸。曾经试过「外扩一个头长以覆盖头」，
    /// 但那会让一个 0 长度的单击得到 32×32 的 Bounds，于是
    /// <c>PushIfMeaningful</c> 的「宽高 &lt; 3 就丢弃」判据失效——
    /// 点一下鼠标就会留下一个退化成点的箭头。这是真实的行为回归，
    /// 所以 Bounds 保持既有语义。代价：头的两侧最多超出 Bounds 一个半头宽，
    /// 只影响 Bounds 的展示范围，不影响绘制（绘制按真实几何走）。
    /// </summary>
    public override Rect Bounds
    {
        get
        {
            var r = new Rect(_from, _to);
            return new Rect(
                Math.Min(r.X, r.Right), Math.Min(r.Y, r.Bottom),
                Math.Abs(r.Width), Math.Abs(r.Height));
        }
    }

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局 / 截图异常时 s 可能是 NaN / 0 / 负数：算下去会造出 NaN 尺寸的图形。
        if (!(s > 0)) return;

        var shape = ArrowheadGeometry.Head(
            _from.X, _from.Y, _to.X, _to.Y, _head, HeadSize);

        // 主轴线：终点退到肩点（见类注释）。缩到 0 长时 Line 会退化成一个点，
        // WPF 能画（不会抛），但看起来像一坨色块，所以干脆不画。
        var shoulder = ShoulderOf(shape);
        if (shoulder is not null && !PointsCoincide(_from, shoulder.Value))
        {
            var line = new Line
            {
                X1 = ox + _from.X * s, Y1 = oy + _from.Y * s,
                X2 = ox + shoulder.Value.X * s, Y2 = oy + shoulder.Value.Y * s,
                Stroke = BrushOf(_color),
                StrokeThickness = Math.Max(1.5, 3 * s),
                IsHitTestVisible = false,
            };
            ApplyDash(line, s);
            layer.Children.Add(line);
        }

        AddHead(layer, ox, oy, s, shape);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var shape = ArrowheadGeometry.Head(
            _from.X, _from.Y, _to.X, _to.Y, _head, HeadSize);

        var shoulder = ShoulderOf(shape);
        if (shoulder is not null && !PointsCoincide(_from, shoulder.Value))
        {
            var pen = new Pen(BrushOf(_color), 3);
            var pattern = StrokeDash.Pattern(_style);
            if (pattern is not null)
            {
                // 画笔烘焙到原图像素，虚线节奏用**原图像素**的绝对长度，
                // 不随缩放变化（预览里的 DashStyle 会乘 StrokeThickness，见 ApplyDash）。
                pen.DashStyle = new DashStyle(pattern, 0);
            }
            dc.DrawLine(pen, _from, new Point(shoulder.Value.X, shoulder.Value.Y));
        }

        DrawHead(dc, shape);
    }

    /// <summary>
    /// 主轴的终点：「肩点」。取头型 Points 里**沿主轴回退最远**的那个非尖端顶点？
    /// 不行——横杠的两个端点在轴上是零回退。所以这里直接按 Core 的同一公式重算：
    /// 肩点 = 终点 - dir * minSize。
    ///
    /// 为什么要重算而不是让 Core 多返回一个字段：肩点是**主轴**的端点，
    /// 头型几何（三角/横杠/菱形/圆）并不都需要它；把它塞进 <see cref="ArrowheadShape"/>
    /// 会让"头型描述"混入"轴线裁剪"这个渲染决策。代价是这里算一次 sqrt。
    ///
    /// 返回 null = 头型没有可让位的主轴（<see cref="ArrowheadKind.None"/> 时不裁剪，
    /// 因为根本没有头吃掉那段线）。
    /// </summary>
    private (double X, double Y)? ShoulderOf(ArrowheadShape shape)
    {
        // None（以及占位头型被归一化后的情况）由 Core 的 Normalize 决定；
        // 这里判"是否真的是 None"用 Points 为空的非圆形头型来兜底不成立，
        // 所以直接读归一化结果。
        if (ArrowheadGeometry.Normalize(_head) == ArrowheadKind.None) return null;

        var dx = _to.X - _from.X;
        var dy = _to.Y - _from.Y;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-9 || !double.IsFinite(len)) return (_to.X, _to.Y);

        // 与 Core 完全同一套夹取：三角/横杠/圆是 len*0.5，菱形是 len*0.25。
        var maxSize = len * (ArrowheadGeometry.Normalize(_head) == ArrowheadKind.Diamond
            ? 0.25
            : 0.5);
        var minSize = Math.Min(HeadSize, maxSize);

        return (_to.X - dx / len * minSize, _to.Y - dy / len * minSize);
    }

    private static bool PointsCoincide(Point a, (double X, double Y) b) =>
        Math.Abs(a.X - b.X) < 1e-9 && Math.Abs(a.Y - b.Y) < 1e-9;

    /// <summary>
    /// 预览里把线型设成 <c>DashStyle</c>。
    ///
    /// ⚠ WPF 的 <c>DashStyle.Dashes</c> 单位是 **StrokeThickness 的倍数**，
    /// 而烘焙时 <c>DrawingContext</c> 也是同一规则。两边都用同一份
    /// <see cref="StrokeDash.Pattern"/>，所以节奏一致。
    /// 预览的线宽是 <c>Math.Max(1.5, 3*s)</c>，缩放小的时候节奏会被压扁——
    /// 这是 WPF 的既定行为，烘焙用的是固定 3 宽，所以放大图上会略有出入（可接受）。
    /// </summary>
    private void ApplyDash(Shape line, double s)
    {
        var pattern = StrokeDash.Pattern(_style);
        if (pattern is null) return;

        // 把绝对像素换算成"线宽倍数"，让预览的节奏接近烘焙。
        var thickness = Math.Max(1.5, 3 * s);
        var dashes = new DoubleCollection(pattern.Length);
        foreach (var d in pattern) dashes.Add(d / thickness);
        line.StrokeDashArray = dashes;
    }

    /// <summary>预览：按头型画多边形 / 折线 / 圆（带缩放到画布坐标）。</summary>
    private void AddHead(Canvas layer, double ox, double oy, double s, ArrowheadShape shape)
    {
        if (shape.IsCircle)
        {
            // 圆以终点为心、直径 = CircleDiameter。退化（直径 ≤ 0）时不画。
            if (!(shape.CircleDiameter > 0)) return;
            var d = shape.CircleDiameter * s;
            var ellipse = new Ellipse
            {
                Width = d,
                Height = d,
                Fill = BrushOf(_color),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(ellipse, ox + _to.X * s - d / 2);
            Canvas.SetTop(ellipse, oy + _to.Y * s - d / 2);
            layer.Children.Add(ellipse);
            return;
        }

        if (shape.Points.Count == 0) return;

        var brush = BrushOf(_color);
        var thickness = Math.Max(1.5, 3 * s);

        // 开放折线（v0.5.0）：横杠与鱼尾族是多段**不闭合**的线。
        // 用 Polygon 画会把首尾自动连起来——鱼尾会多出一条回连的斜边，
        // 看着像三角形而不是"散开的三条线"。改用 Polyline。
        if (shape.IsOpen)
        {
            var polyline = new Polyline
            {
                Stroke = brush,
                StrokeThickness = thickness,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
            };
            foreach (var p in shape.Points)
            {
                polyline.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
            }
            layer.Children.Add(polyline);
            return;
        }

        var poly = new Polygon { IsHitTestVisible = false };
        foreach (var p in shape.Points)
        {
            poly.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        }

        if (shape.Filled)
        {
            poly.Fill = brush;
        }
        else
        {
            // 空心三角：描边不填充。Fill 必须显式为 null，否则 WPF 用默认值（透明）。
            poly.Fill = null;
            poly.Stroke = brush;
            poly.StrokeThickness = thickness;
            poly.StrokeLineJoin = PenLineJoin.Round;
        }
        layer.Children.Add(poly);
    }

    /// <summary>烘焙：按头型画多边形 / 线段 / 椭圆（原图像素坐标）。</summary>
    private void DrawHead(DrawingContext dc, ArrowheadShape shape)
    {
        var brush = BrushOf(_color);
        const double Thickness = 3;

        if (shape.IsCircle)
        {
            if (!(shape.CircleDiameter > 0)) return;
            var radius = shape.CircleDiameter / 2;
            dc.DrawEllipse(brush, null,
                new Point(_to.X, _to.Y), radius, radius);
            return;
        }

        if (shape.Points.Count == 0) return;

        // 开放折线（v0.5.0）：横杠与鱼尾族不闭合。
        // BeginFigure 的第三个参数是 isClosed——闭合会把首尾连起来，
        // 鱼尾会多出一条斜边，看着像三角形。
        var isClosed = !shape.IsOpen;

        // 多边形 / 折线用 StreamGeometry：一次填充、一次描边，比逐个 DrawLine 省。
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            var first = shape.Points[0];
            ctx.BeginFigure(new Point(first.X, first.Y), shape.Filled, isClosed);
            for (var i = 1; i < shape.Points.Count; i++)
            {
                var p = shape.Points[i];
                ctx.LineTo(new Point(p.X, p.Y), true, false);
            }
        }
        geo.Freeze();

        dc.DrawGeometry(
            shape.Filled ? brush : null,
            shape.Filled ? null : new Pen(brush, Thickness) { LineJoin = PenLineJoin.Round },
            geo);

        // 箭头轮廓（v0.5.0）：源码 arrowOutlineWidth 默认 0 = 不画，所以这段默认不执行。
        // 只在调用方显式给了非 0 宽度时，沿同一几何再描一圈。
        if (_outlineWidth > 0)
        {
            dc.DrawGeometry(null, new Pen(BrushOf(_outlineColor), _outlineWidth), geo);
        }
    }

    /// <summary>
    /// 平移 <c>_from</c> / <c>_to</c> 两个端点，返回新实例
    /// （头型、线型、颜色、轮廓都不变）。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new ArrowAnnotation(
            new Point(_from.X + dx, _from.Y + dy),
            new Point(_to.X + dx, _to.Y + dy),
            _color, _head, _style, _outlineColor, _outlineWidth);
}

/// <summary>自由画笔：一串点连成折线。</summary>
public sealed class StrokeAnnotation : Annotation
{
    private readonly IReadOnlyList<Vec2> _points;
    private readonly Color _color;

    public StrokeAnnotation(IReadOnlyList<Vec2> points, Color color)
    {
        _points = StrokePoints.Simplify(points, 4.0);
        _color = color;
    }

    /// <summary>
    /// 平移专用：直接接管**已简化过**的点集，不再走一遍 <see cref="StrokePoints.Simplify"/>。
    ///
    /// 为什么不复用公开构造函数：<c>Simplify</c> 的补点判据是「相邻点距离 &gt; minSpacing」，
    /// 简化结果里最后一段本来就允许残留 &gt; minSpacing 的间隔，浮点误差还可能让某个
    /// 恰好等于 minSpacing 的间隔被判成"大于"。二次简化在最坏情况下会插进几乎重合的点，
    /// 平移不改变任何点间距离，所以这里直接接管，保证几何**逐点**与平移前一致。
    ///
    /// 参数类型刻意用 <c>Vec2[]</c> 而不是 <c>IReadOnlyList&lt;Vec2&gt;</c>：
    /// 与公开构造函数的签名区分开，避免误调用。
    /// </summary>
    private StrokeAnnotation(Vec2[] points, Color color)
    {
        _points = points;
        _color = color;
    }

    public override Rect Bounds
    {
        get
        {
            if (_points.Count == 0) return Rect.Empty;
            var minX = _points.Min(p => p.X);
            var minY = _points.Min(p => p.Y);
            var maxX = _points.Max(p => p.X);
            var maxY = _points.Max(p => p.Y);
            return new Rect(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY));
        }
    }

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        var poly = new Polyline
        {
            Stroke = BrushOf(_color),
            StrokeThickness = Math.Max(1.5, 3 * s),
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        foreach (var p in _points) poly.Points.Add(new Point(ox + p.X * s, oy + p.Y * s));
        layer.Children.Add(poly);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        if (_points.Count < 2) return;
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(_points[0].X, _points[0].Y), false, false);
            for (var i = 1; i < _points.Count; i++)
            {
                ctx.LineTo(new Point(_points[i].X, _points[i].Y), true, false);
            }
        }
        geo.Freeze();
        dc.DrawGeometry(null, new Pen(BrushOf(_color), 3), geo);
    }

    /// <summary>
    /// 平移点集 <c>_points</c> 的每个 <see cref="Vec2"/>，返回新实例（颜色不变）。
    /// 点集已简化过，平移不改变点间距离，所以直接接管而不重复简化（见私有构造函数）。
    /// </summary>
    public override Annotation Translate(double dx, double dy)
    {
        var moved = new Vec2[_points.Count];
        for (var i = 0; i < _points.Count; i++)
        {
            moved[i] = new Vec2(_points[i].X + dx, _points[i].Y + dy);
        }
        return new StrokeAnnotation(moved, _color);
    }
}

/// <summary>
/// 涂抹式马赛克（微信风格）：记录涂抹轨迹 + 笔刷半径，
/// 烘焙时按轨迹把覆盖到的块真的像素化。
/// </summary>
public sealed class MosaicAnnotation : Annotation
{
    private readonly IReadOnlyList<Vec2> _path;
    private readonly double _radius;
    private readonly int _blockSize;

    /// <summary>
    /// 源图快照（v0.5.1），用于预览时显示**真实**马赛克。
    ///
    /// v0.5.0 及以前预览画的是半透明灰块纯占位，用户实测反馈「马赛克就是一个灰色的块」——
    /// 灰块既不反映像素化的样子，也让人怀疑工具坏了。现在把源图带进来，
    /// 预览逐块调 <see cref="MosaicSampler.TrySampleTile"/> 取平均色，
    /// 与烘焙阶段的 <c>AnnotationRenderer.PixelateRect</c> 走**同一个函数**，
    /// 所以拖动时看到的就是松手后的样子。
    ///
    /// 为 null 时（旧调用点、或源图转换失败）退回半透明灰块占位。
    /// 这条降级路径必须留着：预览是"锦上添花"，不能因为它把画马赛克这件事弄挂。
    /// </summary>
    private readonly SourceFrame? _source;

    public MosaicAnnotation(IReadOnlyList<Vec2> path, double radius, int blockSize = 9)
        : this(path, radius, blockSize, null)
    {
    }

    /// <summary>v0.5.1 完整构造：带源图，预览即可看到真实像素化。</summary>
    public MosaicAnnotation(
        IReadOnlyList<Vec2> path, double radius, int blockSize, SourceFrame? source)
    {
        _path = path;
        _radius = Math.Max(2, radius);
        _blockSize = Math.Max(2, blockSize);
        _source = source;
    }

    public override Rect Bounds
    {
        get
        {
            var b = MosaicBrush.ComputeTiles(_path, _radius, _blockSize).Bounds;
            return new Rect(b.X, b.Y, Math.Max(1, b.Width), Math.Max(1, b.Height));
        }
    }

    /// <summary>
    /// 预览：直接画**真实**像素化结果（v0.5.1）。
    ///
    /// 每个块用源图对应区域的平均色填充，与烘焙阶段的
    /// <c>AnnotationRenderer.PixelateRect</c> 走同一个 MosaicSampler，
    /// 所以拖动时看到的就是松手后的样子。
    ///
    /// 渲染顺序必须是**先裁后画**：块是姑且对齐到 blockSize 网格的方格，
    /// 图边缘那一圈的块会伸到图外。这里用 <see cref="SourceFrame.TrySampleTile"/>
    /// 拿到的裁剪后矩形来决定画多大，而不是直接用 tile 的宽高——
    /// 否则预览会在图外多画出黑边那部分，烘焙却只填图内半块，两者不一致。
    ///
    /// 源图不可用时退回半透明灰块（仅作"这里会被打码"的提示）。
    /// </summary>
    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局 / 截图异常时 s 可能是 NaN / 0 / 负数：乘下去会造出 NaN 尺寸的矩形，WPF 会抛。
        // !(s > 0) 而不是 s <= 0——NaN 参与比较恒为 false，只有取反才拦得住。
        if (!(s > 0)) return;

        var brush = MosaicBrush.ComputeTiles(_path, _radius, _blockSize);

        foreach (var t in brush.Tiles)
        {
            if (_source is not null
                && _source.TrySampleTile(t, out var area, out var color))
            {
                // 有源图：画真实平均色，尺寸用**裁剪后**的落点。
                var r = new Rectangle
                {
                    Width = area.Width * s,
                    Height = area.Height * s,
                    // 不透明实色：与烘焙结果一致。带透明度会让底下的原图透上来，
                    // "像素化"看着像蒙了一层纱——那正是用户抱怨的旧观感。
                    Fill = new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(r, ox + area.X * s);
                Canvas.SetTop(r, oy + area.Y * s);
                layer.Children.Add(r);
                continue;
            }

            // 没有源图：灰块占位（保留旧行为，只为不崩）。
            // 注意这里仍用 tile 的完整宽高——没有源图就没有"图内/图外"的信息可用，
            // 而且占位块本来就不承诺与烘焙一致。
            var placeholder = new Rectangle
            {
                Width = t.Width * s,
                Height = t.Height * s,
                Fill = new SolidColorBrush(Color.FromArgb(0x99, 0x88, 0x88, 0x88)),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(placeholder, ox + t.X * s);
            Canvas.SetTop(placeholder, oy + t.Y * s);
            layer.Children.Add(placeholder);
        }
    }

    /// <summary>像素化在烘焙阶段由 AnnotationRenderer 统一处理（它需要原图）。</summary>
    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        // 空实现：见 AnnotationRenderer 的像素阶段（PixelateRect）。
    }

    public IReadOnlyList<Vec2> Path => _path;
    public double Radius => _radius;
    public int BlockSize => _blockSize;

    /// <summary>
    /// 平移涂抹轨迹 <c>_path</c>（每个 <see cref="Vec2"/> 加 dx/dy），
    /// 笔刷半径、块大小与**源图**都不变，返回新实例。
    ///
    /// 源图必须带过去：平移后的马赛克仍然要老老实实显示它盖住的那块原图，
    /// 否则拖动一下预览就从"真马赛克"退回灰块占位——看起来像工具坏了。
    /// </summary>
    public override Annotation Translate(double dx, double dy)
    {
        var moved = new Vec2[_path.Count];
        for (var i = 0; i < _path.Count; i++)
        {
            moved[i] = new Vec2(_path[i].X + dx, _path[i].Y + dy);
        }
        return new MosaicAnnotation(moved, _radius, _blockSize, _source);
    }
}

/// <summary>
/// 文字标注。
///
/// v0.4.1 Task 8 增强：字号可变（工具条 A- / A+ 从 <see cref="FontSize"/> 读当前值）、
/// 可切粗体、可换字体。**新增的三个都是可选参数**，既有三参/四参调用行为不变。
/// </summary>
public sealed class TextAnnotation : Annotation
{
    /// <summary>字号下限（与工具条 A- 的夹取范围一致）。</summary>
    public const double MinFontSize = 12;

    /// <summary>字号上限（与工具条 A+ 的夹取范围一致）。</summary>
    public const double MaxFontSize = 48;

    /// <summary>
    /// 默认字号。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasTextStyle::fontSize</c> 默认 30.0（旧值 20 是错的）。
    /// </summary>
    public const double DefaultFontSize = 30;

    /// <summary>
    /// 默认文字颜色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasTextStyle::color</c> 默认 <c>#F4212C</c>（旧值 <c>#ED4B4B</c> 是错的）。
    /// </summary>
    public static readonly Color DefaultColor = Color.FromRgb(0xF4, 0x21, 0x2C);

    /// <summary>默认字体：微软雅黑（既有行为写死的就是它）。</summary>
    public const string DefaultFontFamily = "Microsoft YaHei";

    /// <summary>
    /// 默认描边色。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasTextStyle::stroke</c> 默认 <c>#FFCCC7</c>。
    /// </summary>
    public static readonly Color DefaultStrokeColor = Color.FromRgb(0xFF, 0xCC, 0xC7);

    /// <summary>
    /// 默认描边宽度。**v0.5.0 对齐 Snow Shot**：源码
    /// <c>SnowCanvasTextStyle::strokeWidth</c> 默认 0.0（= 不描边），所以默认外观不变。
    /// </summary>
    public const double DefaultStrokeWidth = 0.0;

    private readonly string _text;
    private readonly double _x;
    private readonly double _y;
    private readonly double _fontSize;
    private readonly Color _color;
    private readonly bool _bold;
    private readonly string _fontFamily;
    private readonly Color _strokeColor;
    private readonly double _strokeWidth;

    /// <summary>
    /// v0.5.0 追加 <paramref name="strokeColor"/> / <paramref name="strokeWidth"/>
    /// 两个可选参数（源码 <c>SnowCanvasTextStyle</c> 的字段）。默认 0 宽，
    /// 所以既有调用点的渲染结果完全不变。
    /// </summary>
    public TextAnnotation(
        string text, double x, double y,
        double fontSize = DefaultFontSize, Color? color = null,
        bool bold = true, string fontFamily = DefaultFontFamily,
        Color? strokeColor = null, double strokeWidth = DefaultStrokeWidth)
    {
        _text = text;
        _x = x;
        _y = y;
        _fontSize = fontSize;
        _color = color ?? DefaultColor;
        _bold = bold;
        // 空字体名会让 Typeface 退化成系统默认字体，但预览的 TextBlock 会静默用默认值，
        // 两边不一致；这里统一收回默认值，保证预览与烘焙同源。
        _fontFamily = string.IsNullOrWhiteSpace(fontFamily) ? DefaultFontFamily : fontFamily;
        _strokeColor = strokeColor ?? DefaultStrokeColor;
        // 负数/NaN 一律当 0（不描边）：描边宽度没有"负宽"语义。
        _strokeWidth = double.IsNaN(strokeWidth) ? 0 : Math.Max(0, strokeWidth);
    }

    /// <summary>描边色（供验证读取）。</summary>
    public Color StrokeColor => _strokeColor;

    /// <summary>描边宽度（供验证读取；0 = 不描边）。</summary>
    public double StrokeWidth => _strokeWidth;

    /// <summary>
    /// 覆盖矩形（**估算法**，不是真实文本度量）。
    ///
    /// ⚠ v0.4.1 Task 8 明确**不动这个公式**：编辑器用它判断"太小的误点要不要丢弃"
    /// （<c>PushIfMeaningful</c> 里的 <c>Bounds.Width &lt; 3</c>），改了会让别的工具的
    /// 丢弃判据跟着变。字号/粗体/字体的增强**不参与**这个估算，属于有意为之。
    /// </summary>
    public override Rect Bounds =>
        new(_x, _y, Math.Max(1, _text.Length * _fontSize * 0.6), _fontSize * 1.4);

    /// <summary>当前字号（工具条 A- / A+ 显示与夹取用）。</summary>
    public int FontSize => (int)Math.Round(_fontSize);

    /// <summary>是否粗体（供验证读取）。</summary>
    public bool Bold => _bold;

    /// <summary>字体名（供验证读取）。</summary>
    public string FontFamily => _fontFamily;

    /// <summary>与 <see cref="_bold"/> 对应的 WPF 字重。</summary>
    private FontWeight Weight => _bold ? FontWeights.Bold : FontWeights.Normal;

    public override void Render(Canvas layer, double ox, double oy, double s)
    {
        // 未布局（或截图异常）时 s 可能是 NaN / 0 / 负数：
        // `Math.Max(8, NaN)` 返回 NaN，直接赋给 FontSize 会抛 ArgumentException（Task 8 探针实测）。
        // 用 !(x > 0) 而不是 x <= 0：NaN 参与任何比较都是 false，只有取反才拦得住它。
        if (!(s > 0)) return;

        var tb = new TextBlock
        {
            Text = _text,
            Foreground = BrushOf(_color),
            FontSize = Math.Max(8, _fontSize * s),
            FontWeight = Weight,
            FontFamily = new FontFamily(_fontFamily),
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(tb, ox + _x * s);
        Canvas.SetTop(tb, oy + _y * s);
        layer.Children.Add(tb);
    }

    public override void Draw(DrawingContext dc, Rect imageBounds)
    {
        var ft = new FormattedText(
            _text,
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily(_fontFamily), FontStyles.Normal, Weight, FontStretches.Normal),
            // 字号 <=0 / NaN 时 FormattedText 会抛 ArgumentOutOfRangeException（Task 8 探针实测）。
            // 只在这里兜底，**不动 _fontSize 字段**——Bounds 的估算公式必须保持原样。
            !(_fontSize > 0) || double.IsNaN(_fontSize) ? MinFontSize : _fontSize,
            BrushOf(_color),
            1.0);

        // 文字描边（v0.5.0）：源码 strokeWidth 默认 0 = 不描边，所以这段默认不执行。
        // 先描边再填充，字形边缘才干净（Geometries 一次拿到轮廓）。
        if (_strokeWidth > 0)
        {
            var pen = new Pen(BrushOf(_strokeColor), _strokeWidth)
            {
                LineJoin = PenLineJoin.Round,
            };
            var geo = ft.BuildGeometry(new Point(_x, _y));
            if (geo is not null)
            {
                dc.DrawGeometry(null, pen, geo);
            }
        }

        dc.DrawText(ft, new Point(_x, _y));
    }

    /// <summary>
    /// 平移文字锚点 <c>_x</c> / <c>_y</c>，返回新实例。
    /// 文案、字号、颜色、粗体、字体、描边全部原样保留。
    /// </summary>
    public override Annotation Translate(double dx, double dy) =>
        new TextAnnotation(
            _text, _x + dx, _y + dy, _fontSize, _color, _bold, _fontFamily,
            _strokeColor, _strokeWidth);
}

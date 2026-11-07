namespace Sillshot.Editor;

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Services;

/// <summary>编辑器当前选中的标注工具。</summary>
public enum EditorTool
{
    None,
    Rect,
    Arrow,
    Pen,
    Mosaic,
    Text,
}

/// <summary>
/// 截图后的编辑悬浮窗（v0.3.2）：默认停在工作区右下角，拖动工具条空白处可移动。
///
/// 设计：所有标注都是**指令对象**（<see cref="Annotation"/>），存进 <see cref="UndoStack{T}"/>；
/// 撤销/重做只是移动这个栈。确认时把原图 + 全部标注**烘焙**成一张新位图返回。
/// </summary>
public partial class EditorOverlay : Window
{
    private readonly BitmapSource _source;
    private readonly UndoStack<Annotation> _annotations = new();

    private EditorTool _tool = EditorTool.None;
    private BitmapSource? _result;

    // 正在拖出的标注（鼠标按下到抬起之间）。
    private Point _dragStart;
    private bool _dragging;
    private List<Vec2>? _penPoints;

    public EditorOverlay(BitmapSource shot)
    {
        InitializeComponent();
        _source = shot;
        Preview.Source = shot;

        // 预览尺寸：不超过工作区的 80%，保持原始宽高比。
        var wa = SystemParameters.WorkArea;
        var maxW = wa.Width * 0.8;
        var maxH = wa.Height * 0.72;      // 留出工具条高度
        var scale = Math.Min(1.0, Math.Min(maxW / shot.PixelWidth, maxH / shot.PixelHeight));
        var w = Math.Max(120, shot.PixelWidth * scale);
        var h = Math.Max(80, shot.PixelHeight * scale);

        CanvasHost.Width = w;
        CanvasHost.Height = h;
        InkLayer.Width = w;
        InkLayer.Height = h;

        // 默认停在工作区右下角，留 24 DIP 边距（工具条高度另算）。
        var estToolbar = 52;
        Width = w + 18;
        Height = h + estToolbar + 26;
        Left = wa.Right - Width - 24;
        Top = wa.Bottom - Height - 24;

        UpdateUndoButtons();
        Loaded += (_, _) => { Activate(); Focus(); };

        // 键盘：Esc 取消、Enter 确认、Ctrl+Z 撤销、Ctrl+Y 重做。
        PreviewKeyDown += OnPreviewKeyDown;

        // 标注交互都落在 InkLayer 上（它在图片之上、透明背景照收鼠标）。
        InkLayer.MouseLeftButtonDown += OnInkDown;
        InkLayer.MouseMove += OnInkMove;
        InkLayer.MouseLeftButtonUp += OnInkUp;

        if (!OcrService.IsAvailable)
        {
            BtnOcr.IsEnabled = false;
            Status.Text = "本机无 OCR 语言包，识别文字不可用";
        }
    }

    /// <summary>模态显示；确认返回烘焙后的位图，取消返回 null。</summary>
    public BitmapSource? ShowForEdit()
    {
        _result = null;
        ShowDialog();
        return _result;
    }

    /// <summary>当前标注数量（供验证读取）。</summary>
    public int AnnotationCount => _annotations.Count;

    // ---------------- 工具选择 ----------------

    private void SelectTool(EditorTool tool)
    {
        _tool = tool;
        SetToolButton(ToolRect, tool == EditorTool.Rect);
        SetToolButton(ToolArrow, tool == EditorTool.Arrow);
        SetToolButton(ToolPen, tool == EditorTool.Pen);
        SetToolButton(ToolMosaic, tool == EditorTool.Mosaic);
        SetToolButton(ToolText, tool == EditorTool.Text);
    }

    private static void SetToolButton(Button b, bool active) =>
        b.FontWeight = active ? FontWeights.Bold : FontWeights.Normal;

    private void OnToolRect(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Rect);
    private void OnToolArrow(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Arrow);
    private void OnToolPen(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Pen);
    private void OnToolMosaic(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Mosaic);
    private void OnToolText(object sender, RoutedEventArgs e) => SelectTool(EditorTool.Text);

    // ---------------- 拖动窗口 ----------------

    /// <summary>工具条空白处按下 → 拖动整个窗口（沿用它自己的坐标，不做额外换算）。</summary>
    private void OnToolbarDrag(object sender, MouseButtonEventArgs e)
    {
        // 点在按钮上时不拖窗口，交给按钮自己的 Click。
        if (e.OriginalSource is Button) return;

        try
        {
            // DragMove 要求左键处于按下状态；事件参数已保证，但捕获态异常时会抛。
            DragMove();
        }
        catch (InvalidOperationException)
        {
            // 拖动被打断（例如鼠标已释放）：忽略，不弹错。
        }
    }

    // ---------------- 标注绘制交互 ----------------

    /// <summary>画布坐标 → 原图像素坐标（预览是等比缩放的）。</summary>
    private Point ToSourcePixel(Point canvasPoint)
    {
        var sx = CanvasHost.Width > 0 ? _source.PixelWidth / CanvasHost.Width : 1;
        var sy = CanvasHost.Height > 0 ? _source.PixelHeight / CanvasHost.Height : 1;
        return new Point(canvasPoint.X * sx, canvasPoint.Y * sy);
    }

    private void OnInkDown(object sender, MouseButtonEventArgs e)
    {
        if (_tool == EditorTool.None) return;

        var p = e.GetPosition(InkLayer);

        if (_tool == EditorTool.Text)
        {
            PromptText(p);
            e.Handled = true;
            return;
        }

        _dragStart = p;
        _dragging = true;
        if (_tool == EditorTool.Pen)
        {
            var sp = ToSourcePixel(p);
            _penPoints = new List<Vec2> { new(sp.X, sp.Y) };
        }
        InkLayer.CaptureMouse();
        e.Handled = true;
    }

    private void OnInkMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        var p = e.GetPosition(InkLayer);

        if (_tool == EditorTool.Pen && _penPoints is not null)
        {
            var sp = ToSourcePixel(p);
            _penPoints.Add(new Vec2(sp.X, sp.Y));
            RedrawInk(tentativePen: _penPoints, tentativeEnd: null);
            return;
        }

        RedrawInk(tentativePen: null, tentativeEnd: p);
    }

    private void OnInkUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (InkLayer.IsMouseCaptured) InkLayer.ReleaseMouseCapture();

        var end = e.GetPosition(InkLayer);
        var startPx = ToSourcePixel(_dragStart);
        var endPx = ToSourcePixel(end);

        switch (_tool)
        {
            case EditorTool.Rect:
                PushIfMeaningful(new RectAnnotation(RectFrom(startPx, endPx)));
                break;

            case EditorTool.Arrow:
                PushIfMeaningful(new ArrowAnnotation(startPx, endPx));
                break;

            case EditorTool.Pen:
                if (_penPoints is { Count: > 1 })
                {
                    PushIfMeaningful(new StrokeAnnotation(_penPoints.ToList()));
                }
                _penPoints = null;
                break;

            case EditorTool.Mosaic:
                PushIfMeaningful(new MosaicAnnotation(RectFrom(startPx, endPx)));
                break;
        }

        RedrawInk(null, null);
    }

    private static Rect RectFrom(Point a, Point b) =>
        new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));

    /// <summary>太小的标注（误点）直接丢弃，别让它们占撤销栈一步。</summary>
    private void PushIfMeaningful(Annotation a)
    {
        if (a.Bounds.Width < 3 || a.Bounds.Height < 3)
        {
            return;
        }
        _annotations.Push(a);
        UpdateUndoButtons();
    }

    // ---------------- 文字工具 ----------------

    /// <summary>点位置弹一个内嵌输入条，回车生成 TextAnnotation。</summary>
    private void PromptText(Point canvasPoint)
    {
        var box = new TextBox
        {
            Width = Math.Max(120, CanvasHost.Width - canvasPoint.X - 8),
            FontSize = 16,
            Padding = new Thickness(4),
            Background = Brushes.White,
            Foreground = Brushes.Black,
        };
        Canvas.SetLeft(box, Math.Max(0, canvasPoint.X));
        Canvas.SetTop(box, Math.Max(0, canvasPoint.Y));
        InkLayer.Children.Add(box);
        box.Focus();

        void Commit()
        {
            var text = box.Text.Trim();
            InkLayer.Children.Remove(box);
            if (text.Length == 0) return;

            var sp = ToSourcePixel(canvasPoint);
            _annotations.Push(new TextAnnotation(text, sp.X, sp.Y));
            UpdateUndoButtons();
            RedrawInk(null, null);
        }

        box.KeyDown += (_, ev) =>
        {
            if (ev.Key == Key.Enter) { Commit(); ev.Handled = true; }
            else if (ev.Key == Key.Escape) { InkLayer.Children.Remove(box); ev.Handled = true; }
        };
        box.LostFocus += (_, _) => Commit();
    }

    // ---------------- 绘制 ----------------

    /// <summary>重画标注层：已提交的全部 + 正在拖出的那个（预览用）。</summary>
    private void RedrawInk(List<Vec2>? tentativePen, Point? tentativeEnd)
    {
        // 保留正在输入的文字框（如果有），其余清掉重画。
        var keepTextBoxes = InkLayer.Children.OfType<TextBox>().ToList();
        InkLayer.Children.Clear();
        foreach (var tb in keepTextBoxes) InkLayer.Children.Add(tb);

        var scaleX = InkLayer.Width > 0 ? InkLayer.Width / _source.PixelWidth : 1;
        var scaleY = InkLayer.Height > 0 ? InkLayer.Height / _source.PixelHeight : 1;

        foreach (var a in _annotations.Snapshot())
        {
            a.Render(InkLayer, scaleX, scaleY);
        }

        // 正在拖的临时预览
        if (_dragging && _tool != EditorTool.Pen && tentativeEnd is not null)
        {
            var rect = RectFrom(_dragStart, tentativeEnd.Value);
            var preview = new Rectangle
            {
                Width = Math.Abs(rect.Width),
                Height = Math.Abs(rect.Height),
                Stroke = _tool == EditorTool.Mosaic ? Brushes.Gray : Brushes.Red,
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                Fill = _tool == EditorTool.Mosaic
                    ? new SolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80))
                    : null,
            };
            Canvas.SetLeft(preview, Math.Min(_dragStart.X, tentativeEnd.Value.X));
            Canvas.SetTop(preview, Math.Min(_dragStart.Y, tentativeEnd.Value.Y));
            InkLayer.Children.Add(preview);
        }

        if (_dragging && _tool == EditorTool.Pen && tentativePen is { Count: > 1 })
        {
            var sp = StrokePoints.Simplify(tentativePen, 4.0);
            var poly = new Polyline
            {
                Stroke = Brushes.Red,
                StrokeThickness = 3,
                StrokeLineJoin = PenLineJoin.Round,
            };
            foreach (var pt in sp)
            {
                poly.Points.Add(new Point(pt.X * scaleX, pt.Y * scaleY));
            }
            InkLayer.Children.Add(poly);
        }
    }

    // ---------------- 撤销 / 重做 ----------------

    private void OnUndo(object sender, RoutedEventArgs e)
    {
        _annotations.Undo();
        UpdateUndoButtons();
        RedrawInk(null, null);
    }

    private void OnRedo(object sender, RoutedEventArgs e)
    {
        _annotations.Redo();
        UpdateUndoButtons();
        RedrawInk(null, null);
    }

    private void UpdateUndoButtons()
    {
        BtnUndo.IsEnabled = _annotations.CanUndo;
        BtnRedo.IsEnabled = _annotations.CanRedo;
    }

    // ---------------- OCR ----------------

    private async void OnOcr(object sender, RoutedEventArgs e)
    {
        if (!OcrService.IsAvailable) return;

        try
        {
            Status.Text = "识别中…";
            var text = await OcrService.RecognizeAsync(_source);
            if (string.IsNullOrWhiteSpace(text))
            {
                Status.Text = "没识别到文字";
                return;
            }

            Status.Text = "已识别 " + text.Length + " 字";
            // 结果放进可复制的只读框（比弹窗省事，也不打断编辑）。
            var dlg = new Window
            {
                Title = "识别结果",
                Width = 520,
                Height = 360,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Content = new TextBox
                {
                    Text = text,
                    IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap,
                    AcceptsReturn = true,
                    Padding = new Thickness(8),
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                },
            };
            dlg.Show();
        }
        catch (Exception ex)
        {
            Log.Error("编辑器 OCR 失败", ex);
            Status.Text = "识别失败";
        }
    }

    // ---------------- 确认 / 取消 ----------------

    private void OnConfirm(object sender, RoutedEventArgs e) => Confirm();
    private void OnCancel(object sender, RoutedEventArgs e) => Cancel();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 正在输入文字时不要抢键。
        if (Keyboard.FocusedElement is TextBox) return;

        if (e.Key == Key.Escape) { Cancel(); e.Handled = true; }
        else if (e.Key == Key.Enter) { Confirm(); e.Handled = true; }
        else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) { OnUndo(null!, null!); e.Handled = true; }
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control) { OnRedo(null!, null!); e.Handled = true; }
    }

    /// <summary>把原图 + 全部标注烘焙成一张新位图。没有标注时直接返回原图（不重绘，省一次开销）。</summary>
    private void Confirm()
    {
        try
        {
            _result = _annotations.Count == 0 ? _source : AnnotationRenderer.Bake(_source, _annotations.Snapshot());
        }
        catch (Exception ex)
        {
            Log.Error("烘焙标注失败，改用原图", ex);
            _result = _source;
        }
        Close();
    }

    private void Cancel()
    {
        _result = null;
        Close();
    }
}

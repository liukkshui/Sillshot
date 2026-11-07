using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Hangline.Core;
using Hangline.Core.Physics;
using Hangline.Diagnostics;
using Hangline.Interop;
using Hangline.Services;

namespace Hangline.Line;

public partial class LineWindow : Window
{
    // 与 PegLayout.LineHeight 同值，但这里是**视图层**的一份独立定义：条子滑动距离、
    // 光标命中带的底缘都按它算。纯逻辑侧（高度百分比换算）用 PegLayout.LineHeight，
    // 两者必须保持一致，改一处要同步另一处。这次暂不合并（合并会牵动布局预算，风险大于收益）。
    public const double LineHeight = 220;

    // 「离开收起」延迟（spec §7：鼠标移出条子 400ms 后自动收起）。
    // 注意这是鼠标离开的收起延迟，与热区呼出/展开的 dwell 150ms 是两回事，别混。
    private const int RetractDelayMs = 400;

    // 夹子占 19..41、绳线在 26..32：给 16..44 一条横贯全宽的“绳子带”，
    // 否则窗口 region 会把绳子和夹子裁掉，绳子只在相框后面露一截。
    private const double RopeBandTop = 16;
    private const double RopeBandBottom = 44;

    // 摆动时相框底角会甩出 sin(30°)*相框高；相框高上限随设置变（默认 88），
    // 不能再按旧的 162 估余量——region/命中带留白按 PegView.AnimationBounds 现算，
    // 这里的竖向余量只剩阴影（blur 24 + depth 6），相框顶 18、底 24 已含在 PegView 高度里。

    // 右边的两个“工具”也必须进 region，否则鼠标根本看不见它们。
    // 撤销钉在绳子带里（16..42），拖出时才让垃圾桶（4..50）顶掉它，二者不共存。
    private const double ChromeMarginRight = 10;
    private const double UndoWidth = 34;
    private const double UndoHeight = 26;
    private const double UndoTop = 16;
    private const double TrashWidth = 132;
    private const double TrashHeight = 46;
    private const double TrashTop = 4;

    private readonly ShotStore _store;
    private readonly Dictionary<Guid, PegView> _pegById = new();
    private readonly List<PegView> _ordered = new();
    private readonly RopeVisual _rope = new() { IsHitTestVisible = false };
    private readonly Spring _spring = new(-LineHeight) { Target = -LineHeight, Damping = 16 };

    /// <summary>滚动过渡的横向弹簧：与条子滑动互不干扰，只负责相框那一下回弹。</summary>
    private readonly Spring _scrollSlide = new(0) { Damping = 14, Stiffness = 150 };
    private long _scrollSlideStart;

    /// <summary>
    /// 整排相框的过渡位移量（DIP）：越大越"跳"，越小越"滑"。
    /// v3.0 从 46 收到 44：滚一格只挪不到半个相框宽，滚轮切图更跟手。
    /// </summary>
    private const double ScrollSlideDistance = 44;

    /// <summary>
    /// 新进视口的相框的入场偏移（DIP）：从一侧轻滑进来，避免凭空闪现。
    /// v3.0 从 28 收到 24：入场滑动更短促，快速连续滚动时不会糊成一片。
    /// </summary>
    private const double ScrollEnterDistance = 24;
    private readonly DispatcherTimer _ticker;
    private readonly DispatcherTimer _retractTimer;
    private readonly ShelfScroll _shelf;
    private readonly Hangline.Core.ViewportPage _viewport;

    /// <summary>
    /// 每个渲染中的相框 → 它在 ordered 列表里的真实索引（v0.3.2）。
    /// 槽位定位用真实索引而非 _ordered 的顺序下标：滚动到中段时可见集合不是从第 0 条起。
    /// </summary>
    private readonly Dictionary<Guid, int> _pegIndex = new();

    /// <summary>滚动期摆动抑制状态（v0.3.2）：避免横向位移与 pendulum 打架。</summary>
    private bool _swaySuppressed;

    /// <summary>
    /// 回弹弹簧（v0.3.5）：状态是「当前偏移相对合法端点的距离」，
    /// 收敛到 0 即回到合法位置。与滚动过渡的 _scrollSlide 是两个独立通道。
    /// </summary>
    private readonly Spring _rebound = new(0) { Stiffness = 160, Damping = 20 };

    /// <summary>是否正在播回弹动画。</summary>
    private bool _rebounding;

    /// <summary>本次回弹的固定终点（松手时算好，动画期间不变）。</summary>
    private double _reboundTo;

    /// <summary>最近一次滚动的时间戳，用于判断"已经停稳了"。</summary>
    private long _lastScrollAtTick;

    /// <summary>滚动停稳后延时解除摆动抑制（约 120ms），避免刚停又滚的抖动。</summary>
    private readonly DispatcherTimer _swayRelease;

    /// <summary>
    /// 连续像素滚动的布局器（v0.3.2 切片 A）。与 <see cref="_viewport"/> 并存：
    /// 偏移量与滚动输入改由它接管，排布仍走 <see cref="_viewport"/> 的切片，
    /// 等切片 B 再把排布也交给它。两侧各 1 张溢出。
    /// </summary>
    private readonly ScrollLayout _layout;
    /// <summary>常驻的光标轮询：条子静止时 ticker 会停，但"移开就收起"必须一直盯。</summary>
    private readonly DispatcherTimer _cursorWatch;
    private DateTime _lastTick;
    private Guid _lastNewestId;
    private int _lastCount = -1;
    private bool _rebuildQueued;
    private bool _dragActive;
    /// <summary>当前配色：true=亮色（深色桌面）。展开前采样桌面亮度决定。</summary>
    private bool _useLightForeground = true;
    /// <summary>当前配色档位（含中性灰）。</summary>
    private LineTone _tone = LineTone.Light;
    /// <summary>这次展开开始的时间戳（Environment.TickCount64）：配合自动收起的宽限期。</summary>
    private long _openedAtTick;
    private HwndSource? _source;
    private bool _closed;
    private int _loggedPegCount = -1;
    private double _loggedWidth = -1;

    public bool IsOpen { get; private set; }

    /// <summary>窗口已关（重建/退出）：调用方不能再 Show 它。</summary>
    public bool IsClosed => _closed;

    /// <summary>每屏最多显示的挂载数（视口宽度）。由 ScreenManager 在读设置后传入。</summary>
    public int VisibleCount { get; set; } = 5;

    /// <summary>设置窗改了「每屏显示数」：原位更新并立即按新窗口重排（ViewOffset 随之 clamp）。</summary>
    public void SetVisibleCount(int count)
    {
        VisibleCount = Math.Clamp(count, 1, 20);
        if (_closed) return;
        RebuildPegs();
    }

    /// <summary>
    /// 视口起始下标：绳子上只渲染 [ViewOffset, ViewOffset+VisibleCount) 的条目。
    /// 写入时 clamp 到合法范围（由 <see cref="Hangline.Core.ViewportPage"/> 保证）。
    /// </summary>
    public int ViewOffset => _viewport.Offset;

    /// <summary>
    /// 已渲染的可见条数（= min(VisibleCount, 剩余未滑的部分)），供布局/region 使用。
    /// </summary>
    public int ViewCount => _viewport.Count;

    /// <summary>本窗口所在显示器的物理边界与缩放；DPI/拓扑变化后由 ScreenManager 或 OnDpiChanged 更新。</summary>
    public ScreenGeometry Geometry { get; private set; }

    /// <summary>ScreenManager 填的显示器标识，只用于日志与重建时保持展开状态。</summary>
    public string DeviceName { get; init; } = "";

    /// <summary>主屏那条线才响应托盘的“显示/隐藏”。</summary>
    public bool IsPrimary { get; init; }

    /// <summary>拖出相框时是否同时写临时 PNG 文件（受设置窗 WriteTempFiles 控制）。</summary>
    public bool AllowTempFiles { get; init; } = true;

    /// <summary>绳子/夹子配色模式：auto / light / dark / grey（见 AppSettings.LineColorMode）。</summary>
    public string LineColorMode { get; init; } = LineColorModeValue.Auto;

    /// <summary>
    /// 相框/便笺的渲染选项（高度上限、便笺字体字号等），由 ScreenManager 从设置构造后传入。
    /// 每条线的所有相框共用一份快照；改设置要靠重建窗口生效（构造函数里已按它算好尺寸）。
    /// </summary>
    private readonly PegOptions _options;

    public LineWindow(ScreenGeometry geometry, ShotStore store, PegOptions? options = null)
    {
        InitializeComponent();
        _store = store;
        _options = options ?? PegOptions.Default;
        Geometry = geometry;
        _viewport = new Hangline.Core.ViewportPage(VisibleCount);
        _layout = new ScrollLayout(geometry.DipWidth, VisibleCount, 1);
        _shelf = new ShelfScroll(this);

        // 滚动停稳后 ~120ms 解除摆动抑制，恢复自然回摆。
        _swayRelease = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _swayRelease.Tick += (_, _) =>
        {
            _swayRelease.Stop();
            if (!_closed) SetSwaySuppressed(false);
        };

        // WPF 的 Left/Top/Width/Height 全是 DIP，这里只当作创建窗口时的提示；
        // 真实外框在 SourceInitialized 里用 SetWindowPos 按物理像素钉死。
        Left = geometry.Left / geometry.Scale;
        Top = geometry.Top / geometry.Scale;
        Width = geometry.DipWidth;
        Height = geometry.DipHeight;
        Slide.Y = -LineHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;

        _ticker = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(8)
        };
        _ticker.Tick += OnTick;

        // 「离开收起」：鼠标移出条子后启动 400ms 计时，tick 到点且鼠标确已不在条子上才收起；
        // 鼠标一回到条子上就取消，防止误收正在操作/刚截完图鼠标还停在屏顶的条子。
        _retractTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(RetractDelayMs)
        };
        _retractTimer.Tick += OnRetractTick;

        // 条子静止时 _ticker 会停，所以"移开就收起"不能只挂在 ticker 上。
        // 这个轮询常驻（只在条子展开时工作），30ms 一次，够跟手又不费 CPU。
        _cursorWatch = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _cursorWatch.Tick += OnCursorWatch;

        SourceInitialized += (_, _) =>
        {
            WindowChrome.MakeToolWindow(this);
            _source = (HwndSource)PresentationSource.FromVisual(this)!;
            _source.AddHook(NoActivateHook);
            ApplyPlacement(log: true);
            };

        // SourceInitialized 之后 WPF 还可能按自己的 DIP 尺寸再摆一次；Loaded 是最后一次纠偏。
        Loaded += (_, _) =>
        {
            ApplyPlacement(log: true);
            LayoutPegs();
        };

        // 窗口关掉后 timer 不能再碰已经拆掉的视觉树（重建时会换新条子）。
        Closed += (_, _) =>
        {
            if (_closed) return;
            _closed = true;
            _ticker.Stop();
            _ticker.Tick -= OnTick;
            _retractTimer.Stop();
            _retractTimer.Tick -= OnRetractTick;
            _cursorWatch.Stop();
            _cursorWatch.Tick -= OnCursorWatch;
            UnsubscribeStore();
            _source?.RemoveHook(NoActivateHook);
            _source = null;
        };

        Stage.Children.Add(_rope);
        // 绳子永远压在相框**下面**。相框的 ZIndex 用的是 ordered.Count - i，
        // 张数一多某些相框会落到 0 甚至负数，和绳子默认的 0 同层时就可能翻到绳上面，
        // 视觉上像"+ 一条细横线切过照片"。给绳子一个固定的最低层，彻底断掉这种可能。
        Panel.SetZIndex(_rope, int.MinValue);
        _store.Changed += OnStoreChanged;
        ShotDragService.DragStarted += OnDragStarted;
        ShotDragService.DragEnded += OnDragEnded;

        // 首帧不是“新图落下”：先把基线种好，避免刚建好的窗口重播落下动画并空转 ticker。
        _lastCount = _store.Shots.Count;
        _lastNewestId = NewestShotId();
        RebuildPegs();
    }

    /// <summary>
    /// 重建/退出时关掉窗口。从未 Show 过的窗口没有 HWND，直接退订即可，
    /// 避免对未创建的窗口调用 Close()。
    /// </summary>
    public void Dispose()
    {
        if (_closed) return;
        if (IsLoaded || IsVisible)
        {
            Close();   // Closed 处理器负责清理
            return;
        }

        _closed = true;
        _ticker.Stop();
        _ticker.Tick -= OnTick;
        _retractTimer.Stop();
        _retractTimer.Tick -= OnRetractTick;
        _cursorWatch.Stop();
        _cursorWatch.Tick -= OnCursorWatch;
        UnsubscribeStore();
        _source?.RemoveHook(NoActivateHook);
        _source = null;
    }

    private void UnsubscribeStore()
    {
        _store.Changed -= OnStoreChanged;
        ShotDragService.DragStarted -= OnDragStarted;
        ShotDragService.DragEnded -= OnDragEnded;
    }

    /// <summary>
    /// 把窗口外框钉成显示器的物理像素矩形。WPF 的 DIP 尺寸不乘缩放；
    /// 只有这里用物理像素，且在 SourceInitialized / Loaded / DPI 变化后都要重新钉。
    /// </summary>
    private void ApplyPlacement(bool log)
    {
        if (_closed || _source is null) return;
        var hwnd = _source.Handle;
        if (hwnd == IntPtr.Zero) return;

        var g = Geometry;
        var ok = NativeMethods.SetWindowPos(
            hwnd, NativeMethods.HWND_TOPMOST,
            g.Left, g.Top, g.Width, g.Height,
            NativeMethods.SWP_NOACTIVATE);

        if (!log) return;

        NativeMethods.GetWindowRect(hwnd, out var rect);
        var dpi = VisualTreeHelper.GetDpi(this);
        Log.Info(
            $"line 放置 device={DeviceName} bounds={g.PhysicalBounds} " +
            $"rect={rect.Left},{rect.Top} {rect.Right - rect.Left}x{rect.Bottom - rect.Top} " +
            $"actual={ActualWidth:0.##}x{ActualHeight:0.##}dip dpi={dpi.DpiScaleX:0.###} ok={ok}");
    }

    /// <summary>缩放变化：物理边界不变，DIP 尺寸和物理外框都要按新缩放重算。</summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);

        var scale = newDpi.DpiScaleX > 0 ? newDpi.DpiScaleX : Geometry.Scale;
        Geometry = Geometry.WithScale(scale);
        Width = Geometry.DipWidth;
        Height = Geometry.DipHeight;
        Log.Info($"line DPI 变化 device={DeviceName} {oldDpi.DpiScaleX:0.###}→{newDpi.DpiScaleX:0.###} " +
                 $"dip={Width:0.##}x{Height:0.##}");

        ApplyPlacement(log: true);
        LayoutPegs();
    }

    private void OnStoreChanged(object? sender, EventArgs e)
    {
        // 一次 store 变更只重建一次：连续 Changed（改钉 + 裁剪）合并到下一轮 UI 消息。
        if (_closed || _rebuildQueued) return;
        _rebuildQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _rebuildQueued = false;
            RebuildPegs();
        }));
    }

    /// <summary>把 store 的内容同步成 Canvas 上的相框；顺序 = 钉住的在前，各组内新的在前。</summary>
    private void RebuildPegs()
    {
        if (_closed) return;

        var ordered = _store.Shots
            .Select((shot, index) => (Shot: shot, Index: index))
            .OrderByDescending(x => x.Shot.Pinned)
            .ThenByDescending(x => x.Shot.CreatedAt)
            .ThenByDescending(x => x.Index)          // 同一时刻：store 里靠后的更新
            .Select(x => x.Shot)
            .ToList();

        var newestId = NewestShotId();

        // v0.3.2：渲染窗口改由 ScrollLayout 决定 —— 完整可见 VisibleCount 张，
        // 左右各多 1 张溢出（半张露在边缘），溢出的同样是真实 PegView。
        // _viewport 仍同步维护，供旧的 ViewOffset/ViewCount 读数继续工作。
        _viewport.VisibleCount = Math.Clamp(VisibleCount, 1, 20);
        _viewport.SetLength(ordered.Count);

        _layout.SetItemCount(ordered.Count);
        var visibleIdx = _layout.VisibleIndices();
        var window = visibleIdx.Select(i => ordered[i]).ToList();

        // 每个渲染中的相框 → 它在 ordered 里的**真实索引**。
        // 槽位定位必须用它，不能用 _ordered 的顺序下标：滚动到中段时可见集合从第 1 条起，
        // 顺序下标 0 对应的其实是真实索引 1，用 0 会算错槽位。
        _pegIndex.Clear();
        for (var k = 0; k < visibleIdx.Count; k++) _pegIndex[window[k].Id] = visibleIdx[k];

        // 只拆真的离开视口（或不复存在）的相框；留下的复用实例，摆动/指针状态都不丢。
        var keep = new HashSet<Guid>(window.Select(s => s.Id));
        foreach (var id in _pegById.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            Stage.Children.Remove(_pegById[id]);
            _pegById.Remove(id);
        }

        var newestZ = ordered.Count + 1;
        _ordered.Clear();
        for (var i = 0; i < window.Count; i++)
        {
            var shot = window[i];
            if (!_pegById.TryGetValue(shot.Id, out var peg))
            {
                peg = new PegView(shot, _store, AllowTempFiles, _options)
                {
                    Tone = _tone,
                    // 滚动中新建的相框要继承当前的抑制状态，否则它会独自摆起来。
                    SuppressSway = _swaySuppressed
                };
                // 相框自己发起动画（往下拽、松手回弹）时，条子得把 ticker 拉起来。
                peg.AnimationNeeded += StartTicking;
                _pegById.Add(shot.Id, peg);
                Stage.Children.Add(peg);
            }
            else
            {
                // store 是原地改 Shot.Pinned（不换对象），颜色得单独刷新。
                peg.RefreshPinned();
            }

            // 最新那张永远最上层：钉住的图排在左边，但不能盖住刚落下的新图。
            Panel.SetZIndex(peg, shot.Id == newestId ? newestZ : ordered.Count - i);
            _ordered.Add(peg);
        }

        LayoutPegs();

        // 只有“真的多了一张、而且最新那张换了、条子确实在屏幕上”才播落下；
        // 删除/重钉/撤销旧图、以及截图期间往隐藏条子里加图都不甩。
        if (IsVisible && ordered.Count > _lastCount && newestId != Guid.Empty && newestId != _lastNewestId)
        {
            if (_pegById.TryGetValue(newestId, out var newestPeg))
            {
                newestPeg.PlayDrop();
                StartTicking();
            }
        }

        _lastCount = ordered.Count;
        _lastNewestId = newestId;
    }

    /// <summary>store 里“最新”的那张（创建时间最近；同一时刻取列表靠后的）。</summary>
    private Guid NewestShotId()
    {
        return _store.Shots
            .Select((shot, index) => (Shot: shot, Index: index))
            .OrderByDescending(x => x.Shot.CreatedAt)
            .ThenByDescending(x => x.Index)
            .Select(x => x.Shot.Id)
            .FirstOrDefault();
    }

    private void LayoutPegs()
    {
        var width = ActualWidth > 0 ? ActualWidth : Width;
        if (double.IsNaN(width) || width < 0) width = 0;

        if (_ordered.Count == 0)
        {
            _rope.Layout(width, Array.Empty<double>());
            UpdateChrome();
                LogPegLayout(width);
            return;
        }

        // v0.3.2：等宽槽位 + 连续偏移定位（取代原来的「整排居中 + 变间距」）。
        //
        // 布局模型：每个相框占一个等宽槽、在槽内水平居中，整体按 _layout.Offset 左移，
        // 于是滚动就是纯位移——不重建、不跳张、跟手。
        //
        // 槽宽怎么定，分两种情况（v0.3.6 修正）：
        //
        // 1) **没有溢出空间**（条目数 < VisibleCount + 2，也就是本来就不需要滚动）：
        //    槽宽 = 视口宽 / 实际条目数 —— 让有限的几张图**均匀铺满整屏**。
        //    早先这里固定按 VisibleCount+2 个槽算，条目少时右边会空出一大截（肉眼看是"右侧一大片空白"）。
        //
        // 2) **有溢出**（条目数够多、真的能滚）：槽宽 = 视口宽 / (VisibleCount + 2)，
        //    给左右各留一张溢出位。这样 7 条正好铺满、每张都能被点到。
        //
        // 为什么第 1 种情况不能也留溢出位：条目不足时留出来的"溢出位"没有内容可放，
        // 就是纯空白——正是需要修掉的那个毛病。
        var overflowEachSide = 1;
        var canScroll = _layout.ItemCount > _layout.VisibleCount + overflowEachSide * 2;
        var slotWidth = _layout.ItemWidth > 0 ? _layout.ItemWidth : width / Math.Max(1, VisibleCount);

        if (!canScroll)
        {
            // 铺满：按实际渲染张数均分整屏。
            slotWidth = width / Math.Max(1, _ordered.Count);
            // 没有可滚区间时把偏移归零：铺满的语义是"这几张正好占满屏、不需要滚"。
            _layout.Offset = 0;
        }
        else
        {
            // 缩窄：把两侧溢出位也算进槽位总数。
            var totalSlots = _layout.VisibleCount + overflowEachSide * 2;
            slotWidth = width / Math.Max(1, totalSlots);
        }
        _layout.SetItemWidth(slotWidth);
        var centers = new List<double>(_ordered.Count);
        // 悬垂：挂载越多绳子中段坠得越狠。weight 用**屏上实际张数**（v0.3.2 起），
        // 不再是全库张数——只挂 1 张时绳子不该按 50 张的重量垂下来。
        var weight = _ordered.Count;
        var maxSag = SuspensionLine.MaxSag(width, weight, baseSag: 10, capacity: 100);
        var sags = new double[_ordered.Count];
        for (var i = 0; i < _ordered.Count; i++)
        {
            // 用**真实索引**定位槽位（见 _pegIndex 注释）；取不到时退回顺序下标。
            var realIndex = _pegIndex.TryGetValue(_ordered[i].Shot.Id, out var ri) ? ri : i;

            // 第 realIndex 个槽：以「视口左缘」为基准，减去连续偏移。
            // 槽宽已经缩窄（见上文），所以两侧溢出张的中心仍落在屏幕内、可被鼠标命中。
            var center = slotWidth * (realIndex + 0.5) - _layout.Offset;
            centers.Add(center);
            _ordered[i].CenterX = center;
            Canvas.SetLeft(_ordered[i], center - _ordered[i].Width / 2);

            // 该相框相对绳带水平位置的下坠量（抛物线：两端 0、中心最深）。
            sags[i] = SuspensionLine.SagAt(width / 2, maxSag, width, center);
            // 相框整体下沉：夹子中心必须落在下沉后的绳子上。
            // RopeVisual 的锚点 = AnchorY + sag；PegView 内夹子中心 = ClipTop + ClipHeight/2。
            // 两边基准要一致，否则出现"绳子沉了、图没沉"的错位（之前写死 14 就差在这里）。
            var anchorInPeg = PegView.ClipTop + PegView.ClipHeight / 2;
            Canvas.SetTop(_ordered[i], RopeVisual.AnchorY + sags[i] - anchorInPeg);
        }

        _rope.Layout(width, centers, sags);
        UpdateChrome();
        LogPegLayout(width);
    }

    /// <summary>相框数量或条子宽度变化时记一行，方便从日志核对“都在屏内”。</summary>
    private void LogPegLayout(double width)
    {
        if (_ordered.Count == _loggedPegCount && Math.Abs(width - _loggedWidth) <= 0.5) return;
        _loggedPegCount = _ordered.Count;
        _loggedWidth = width;
        var right = _ordered.Count > 0
            ? _ordered.Max(p => Canvas.GetLeft(p) + p.Width)
            : 0;
        Log.Info($"line 相框布局 device={DeviceName} n={_ordered.Count} " +
                 $"width={width:0.##}dip right={right:0.##}dip");
    }


    /// <summary>
    /// 右边工具区的可见性：拖出时只有垃圾桶，平时只有（可撤销时）↩。
    /// 改完必须调用 LayoutPegs 重新定位。
    /// </summary>
    private void UpdateChrome()
    {
        if (_closed) return;

        TrashZone.Visibility = _dragActive ? Visibility.Visible : Visibility.Collapsed;
        UndoButton.Visibility = !_dragActive && _store.CanUndo ? Visibility.Visible : Visibility.Collapsed;
    }

    // 拖出 = 全局 OLE 拖拽：拖动期间鼠标会离开本窗口，只有 DragStarted/DragEnded 这对事件
    // 能可靠地界定“垃圾桶该不该存在”。
    private void OnDragStarted(Guid shotId)
    {
        if (_closed) return;
        _dragActive = true;
        UpdateChrome();
    }

    private void OnDragEnded()
    {
        if (_closed) return;
        _dragActive = false;
        UpdateChrome();
    }

    private void OnUndoClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var restored = _store.Undo();
            Log.Info(restored ? "撤销成功：恢复一张截图" : "撤销未生效：目标已被淘汰或已无可撤销项");
        }
        catch (Exception ex)
        {
            Log.Error("撤销失败", ex);
        }

        // Undo 失败（目标被淘汰）时 store 不发 Changed，撤销按钮得自己刷新。
        UpdateChrome();
    }

    private void OnTrashDragOver(object sender, DragEventArgs e)
    {
        e.Effects = _dragActive && ShotDragService.CurrentShotId is not null
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnTrashDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = DragDropEffects.None;

        var id = ShotDragService.CurrentShotId;
        if (!_dragActive || id is null) return;

        var removed = _store.Remove(id.Value);
        e.Effects = DragDropEffects.Copy;
        Log.Info($"拖入垃圾桶 shot={id} 移除={removed} 可撤销={_store.CanUndo}");
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        // 自己拖出去的那次不算拖入：否则把相框拖回条子上会复制出一张重复图。
        var incoming = !_dragActive && e.Data.GetDataPresent(DataFormats.FileDrop);
        e.Effects = incoming ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        try
        {
            e.Handled = true;
            if (_dragActive || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.None;
                return;
            }

            if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;

            // 只认图片扩展名；null/空列表/不支持的类型都安静拒绝。
            var path = ImageFileFilter.FirstSupported(files);
            if (path is null)
            {
                Log.Info("拖入被忽略：没有受支持的图片文件");
                e.Effects = DragDropEffects.None;
                return;
            }

            var image = LoadDroppedImage(path);
            _store.Add(image);
            SlideIn();
            e.Effects = DragDropEffects.Copy;
            Log.Info($"拖入截图成功 path={path} {image.PixelWidth}x{image.PixelHeight} 共{_store.Shots.Count}张");
        }
        catch (Exception ex)
        {
            e.Effects = DragDropEffects.None;
            Log.Error("拖入截图失败", ex);
        }
    }

    /// <summary>
    /// 从磁盘解码但不锁文件：OnLoad 在 EndInit 时就把像素读进内存，之后关流也不会失效。
    /// 注意不能加 BitmapCreateOptions.IgnoreImageCache —— 没有 UriSource 时 WPF 的
    /// FinalizeCreation 会在 ImagingCache.RemoveFromCache 里抛 ArgumentNullException。
    /// </summary>
    private static BitmapSource LoadDroppedImage(string path)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        return image;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        LayoutPegs();

        // WM_DPICHANGED 会让 WPF 按建议矩形改物理尺寸；若 DIP 尺寸偏离整块屏，重新钉死外框。
        if (_closed || _source is null || (!IsLoaded && !IsVisible)) return;
        if (Math.Abs(ActualWidth - Geometry.DipWidth) > 0.5 ||
            Math.Abs(ActualHeight - Geometry.DipHeight) > 0.5)
        {
            ApplyPlacement(log: false);
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = (now - _lastTick).TotalSeconds;
        _lastTick = now;

        var slideSettled = _spring.Step(dt);
        Slide.Y = _spring.Value;

        // 滚动过渡：只让**相框**横向滑一下，绳子保持不动。
        // 之前把 RenderTransform 加在 Stage 上，而绳子是 Stage 的子元素，
        // 于是整条绳跟着一起平移，视觉上像绳子被拖着走，很别扭。
        var scrollSettled = _scrollSlide.Step(dt);
        if (scrollSettled) _scrollSlide.JumpTo(0);
        var entering = DecayEnterOffsets();
        ApplyScrollOffset(_scrollSlide.Value);
        if (entering) scrollSettled = false;   // 还有相框没滑到位，继续 tick

        // v0.3.5：两端弹性回弹。弹簧没停就继续 tick，停了才算可收工。
        var reboundSettled = StepRebound(dt);

        var pegsSettled = true;
        foreach (var peg in _ordered)
        {
            if (!peg.StepSway(dt)) pegsSettled = false;
        }

        // 滑入/滑出停稳还不算完：还有任何相框在摆、或滚动过渡/回弹没停，就要继续 tick。
        if (slideSettled && pegsSettled && scrollSettled && reboundSettled)
        {
            _ticker.Stop();
            Log.Debug($"ticker settled device={DeviceName} target={_spring.Target:0.##} slideY={Slide.Y:0.##}");
        }
    }

    public void SlideIn()
    {
        if (_closed) return;

        // 用 IsOpen 判断"是不是真的从收起状态重新展开"。
        // 不能用 IsVisible：SlideOut 只是把窗口滑出屏幕、并没有 Hide()，
        // 所以收起后 IsVisible 依然是 true —— 用它判断会让每次呼出都被当作
        // "已经展开着"，于是永远不播摆动（那正是"呼出没有摇摆"的原因）。
        var wasRetracted = !IsOpen;

        IsOpen = true;
        _openedAtTick = Environment.TickCount64;   // 重新给宽限期

        // 采样必须在条子还不可见时做：否则抓到的是自己的绳子/相框，亮度就错了。
        if (!IsVisible) RefreshForegroundForDesktop();

        if (!IsVisible) Show();
        _spring.Target = 0;
        StartTicking();
        StartCursorWatch();

        // 「再次呼出时重新加载物理动画」：只有从收起状态重新展开才给相框起摆。
        // 若上一轮本来就没收起（鼠标贴在顶边反复触发 Hotspot），重复给所有相框
        // 重置摆角会让物理引擎反复从零积分 —— 那既抖又白烧 CPU，正是卡顿的来源。
        if (wasRetracted) PlayRevealSway();
    }

    /// <summary>
    /// 条子从屏顶滑下来时，给每个相框一个很小的初始摆角，方向左右交错，
    /// 幅度只有挂新图时的一半左右——目的是"被带动的余韵"，不是喧宾夺主。
    /// 之后靠同一个 penduluem 自然衰减停住。
    /// </summary>
    private void PlayRevealSway()
    {
        if (_ordered.Count == 0) return;

        for (var i = 0; i < _ordered.Count; i++)
        {
            // 交错方向：偶数向右、奇数向左，视觉上像整条绳被晃了一下。
            var dir = i % 2 == 0 ? 1 : -1;
            _ordered[i].PlayRevealSway(dir);
        }
    }

    /// <summary>
    /// 按设置的配色模式决定绳子/夹子用哪一档：
    /// auto 才去采样桌面亮度，其余三档直接用固定值，不花抓屏成本。
    /// </summary>
    private void RefreshForegroundForDesktop()
    {
        var tone = ResolveTone();
        _tone = tone;
        _useLightForeground = tone == LineTone.Light;

        // 无条件重新推到视觉层：不能因为"值没变"就跳过——
        // 相框是重建/增删时新建的，它们不会继承旧状态，必须每次展开都刷一遍。
        _rope.Tone = tone;
        foreach (var peg in _ordered) peg.Tone = tone;

        Log.Debug($"前景配色 applied device={DeviceName} mode={LineColorMode} -> {tone} pegs={_ordered.Count}");
    }

    private LineTone ResolveTone()
    {
        switch (LineColorModeValue.Normalize(LineColorMode))
        {
            case LineColorModeValue.Light: return LineTone.Light;
            case LineColorModeValue.Dark: return LineTone.Dark;
            case LineColorModeValue.Grey: return LineTone.Grey;
            default:
                // auto：采样桌面亮度。深色桌面 → 亮色，浅色桌面 → 暗色。
                return LightnessProbe.PreferLightForeground(Geometry) ? LineTone.Light : LineTone.Dark;
        }
    }

    /// <summary>
    /// 显示器重建后恢复「本来展开」的条子：直接出现在终点，不重播滑入动画，
    /// 避免每次重建都闪一下或在屏幕上再滑一次。
    /// </summary>
    public void ShowRestored()
    {
        if (_closed) return;
        IsOpen = true;
        _openedAtTick = Environment.TickCount64;
        _spring.JumpTo(0);
        Slide.Y = 0;
        if (!IsVisible) Show();
        StartCursorWatch();
    }

    public void SlideOut()
    {
        if (_closed) return;
        IsOpen = false;
        _spring.Target = -LineHeight;
        StartTicking();
        // 收起是明确的用户指令，同时撤销任何挂起的自动收起，避免动画期间再被 tick 误拽。
        _retractTimer.Stop();
        _cursorWatch.Stop();

        // 「自动收起时立刻暂停」：条子正在滑出屏幕，没人在看相框晃，
        // 继续积分只是白烧 CPU（频繁收起+呼出时这就是顿挫的来源）。
        // 直接把摆动冻结；下次展开由 PlayRevealSway 重新加载。
        foreach (var peg in _ordered) peg.FreezeSway();
    }

    /// <summary>
    /// 鼠标进入条子：取消待收起的计时。正在操作条子（拖相框、点撤销、刚截完图鼠标还停在屏顶）
    /// 时这点很关键——不能因为指针短暂越界就被 400ms 后误收。
    /// </summary>
    private void OnRootMouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _retractTimer.Stop();
    }

    /// <summary>
    /// 鼠标离开条子：启动 400ms 自动收起计时。tick 里还会再确认光标确实不在条子上才收。
    /// （WPF 的 Enter/Leave 在 region 裁剪过的分层窗口上不可靠，真正的判定在 OnRetractTick
    ///   和 _cursorWatch 里用 GetCursorPos 复核，这两个事件只是快速路径。）
    /// </summary>
    private void OnRootMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_closed || !IsVisible) return;   // 截图 Hide 等不可见场景不该排自动收起
        _retractTimer.Stop();
        _retractTimer.Start();
    }

    /// <summary>
    /// 光标是否落在"条子可见范围"里（物理像素判定）。
    ///
    /// 为什么不用 IsMouseOver：本窗口是被 region 裁剪过的透明分层窗口，
    /// WPF 的进出事件在这种窗口上不可靠——裁掉的地方永不产生 Enter，
    /// 光标从别的窗口滑进来也可能收不到，于是"移开就收起"时灵时不灵。
    /// 这里直接问 GetCursorPos，判定范围 = 屏幕顶边到条子当前底边。
    /// </summary>
    private bool IsCursorInsideLine()
    {
        var cursor = NativeMethods.CursorPhysical();
        if (cursor is null) return false;

        var g = Geometry;
        var b = g.PhysicalBounds;

        // 竖直方向：从屏幕顶边到条子当前底缘（滑动中按 Slide.Y 算实际位置）。
        var bottomPx = b.Top + (int)Math.Ceiling((LineHeight + Slide.Y) * g.Scale);

        return cursor.Value.X >= b.Left && cursor.Value.X < b.Right
            && cursor.Value.Y >= b.Top && cursor.Value.Y < bottomPx;
    }

    private void OnRetractTick(object? sender, EventArgs e)
    {
        _retractTimer.Stop();
        // 双重确认：计时走满 + 光标确实已不在条子上，才收起。
        if (_closed || !IsOpen) return;
        if (IsCursorInsideLine()) return;
        SlideOut();
    }

    /// <summary>
    /// 常驻光标轮询：条子展开期间一直盯着光标位置。
    /// 光标不在条子上 → 排一次 400ms 后收起；光标回到条子上 → 立刻取消。
    ///
    /// 关键：条子刚展开时给一个宽限期（长度来自设置 PegOptions.DwellMs，默认 1.5 秒）。
    /// 截图完成后条子是程序自动弹出来的，此时光标必然不在条子上（用户还在拖框），
    /// 没有宽限期就会 400ms 后立刻被收回，用户根本看不到刚截的图。
    /// </summary>
    private void OnCursorWatch(object? sender, EventArgs e)
    {
        if (_closed || !IsOpen || !IsVisible)
        {
            _retractTimer.Stop();
            return;
        }

        // 刚展开的宽限期内不判收起，让用户有时间看到条子并把光标移进来。
        // 宽限期长度来自设置（PegOptions.DwellMs）；_options 是构造时快照，
        // 改动设置后由 ScreenManager 重建窗口带入新值，故这里直接读即可。
        if (Environment.TickCount64 - _openedAtTick < _options.DwellMs) return;

        if (IsCursorInsideLine())
        {
            _retractTimer.Stop();
        }
        else if (!_retractTimer.IsEnabled)
        {
            _retractTimer.Start();
        }
    }

    /// <summary>
    /// 遮蔽基类 Show/Hide：截图前 App 调 line.Hide() 时窗口一起藏好，恢复时再放回。
    /// （底板层已移除：条子现在直接浮在桌面上，不再有铺满屏幕的深色背景。）
    /// </summary>
    public new void Show()
    {
        if (_closed) return;
        base.Show();
    }

    public new void Hide()
    {
        base.Hide();
    }

    /// <summary>是否有相框正在摆动/下拽（决定 region 用大留白还是紧留白）。</summary>
    private bool AnyPegAnimating()
    {
        foreach (var peg in _ordered)
        {
            if (!peg.IsSettled) return true;
        }
        return false;
    }

    private void StartTicking()
    {
        _lastTick = DateTime.UtcNow;
        if (!_ticker.IsEnabled) _ticker.Start();
    }

    private void StartCursorWatch()
    {
        if (_closed) return;
        if (!_cursorWatch.IsEnabled) _cursorWatch.Start();
    }

    // ---------------- 横向滚动（滚轮 / 拖绳 / 触摸板） ----------------
    //
    // 命中区域只收敛到「绳带 + 任一可见 PegView」，绝不扩散到整个窗口——
    // 这样滚动既不挡窗口其余区域，也保持 region 裁走的地方「点击穿透」的现有行为
    // （本窗口 WindowStyle=None 无系统标题栏按钮，但命中收紧到绳带同样安全）。

    /// <summary>连续滚动偏移（像素，v0.3.2 切片 A）。供验证与回弹逻辑读取。</summary>
    public double LayoutOffset => _layout.Offset;

    /// <summary>
    /// 连续像素滚动（滚轮 / 拖绳 / 触摸板统一入口，v0.3.2 切片 A）。
    /// 与旧的 <see cref="ScrollBy"/> 的区别：这里 delta 是**像素**，偏移保持小数，
    /// 不存在「一次跳一整张」的限位。
    ///
    /// 关键：滚动**不重建**相框，只按新偏移重算位置——复用现有 PegView 实例，
    /// 所以是连续跟手的滑动，而不是整屏换页后的重新挂载。
    /// </summary>
    public void ScrollByPixels(double delta)
    {
        if (_closed) return;
        var before = _layout.Offset;
        _layout.ScrollByPixels(delta);
        if (Math.Abs(_layout.Offset - before) < 0.01) return;

        // 滚动到条目边界时，可见索引集合会变（新的条目进来、旧的出去），
        // 这时必须重建一组 PegView 实例；集合没变时只重排，保持跟手。
        var needRebuild = _layout.VisibleIndices().Count != _ordered.Count;
        if (needRebuild) RebuildPegs();
        else LayoutPegs();

        // 滚动期抑制相框摆动（v0.3.2）：不抑制的话横向位移会和 pendulum 叠加成抖动。
        SetSwaySuppressed(true);
        _lastScrollAtTick = Environment.TickCount64;
        _swayRelease.Stop();
        _swayRelease.Start();

        // 过渡位移方向：内容往滚动的反方向滑一下（沿用既有手感的符号约定）。
        var d = _layout.Offset > before ? 1 : -1;
        PlayScrollSlide(-d);
    }

    /// <summary>批量切换所有相框的摆动抑制状态。</summary>
    private void SetSwaySuppressed(bool suppressed)
    {
        if (_swaySuppressed == suppressed) return;
        _swaySuppressed = suppressed;
        foreach (var peg in _ordered) peg.SuppressSway = suppressed;
    }

    /// <summary>
    /// 松手/滚轮停下后把越界偏移**弹回**合法区间（v0.3.5）。
    ///
    /// 不再瞬间归位：记下"当前越界偏移 → 合法端点"这段距离，交给弹簧逐帧回弹，
    /// 视觉上就是内容被轻轻弹回去（像浏览器滚到顶/底继续拉再松手）。
    ///
    /// 没越界就什么都不做，返回 false。
    /// </summary>
    public bool SettleScroll()
    {
        if (_closed) return false;
        if (!_layout.IsOverscrolled) return false;

        // 注意顺序：先读目标的合法端点，再用它当弹簧终点。
        // ReboundTarget 不改变当前偏移，所以此刻 _layout.Offset 仍是越界值。
        var from = _layout.Offset;
        var to = _layout.ReboundTarget;

        _rebound.JumpTo(from - to);   // 用「相对目标的偏移量」当弹簧状态，收敛到 0 即归位
        _rebound.Target = 0;
        _reboundTo = to;              // 终点固定，动画期间不重算（否则越过合法点后基准会漂）
        _rebounding = true;
        StartTicking();
        Log.Debug($"回弹 device={DeviceName} from={from:0.##} to={to:0.##}");
        return true;
    }

    /// <summary>
    /// 每帧把回弹弹簧推进一格，并把结果写回布局偏移。
    /// </summary>
    /// <returns>true 表示回弹已停止。</returns>
    private bool StepRebound(double dt)
    {
        if (!_rebounding) return true;

        var settled = _rebound.Step(dt);
        if (settled) _rebound.JumpTo(0);

        // 弹簧值 =「当前偏移相对固定终点的距离」，加回终点即真实偏移。
        // 终点必须用松手时算好的 _reboundTo，不能每帧读 ReboundTarget ——
        // 一旦越过合法点，target 会变成「自身」，基准就漂了、回弹会卡住不动。
        _layout.Offset = _reboundTo + _rebound.Value;

        if (_layout.VisibleIndices().Count != _ordered.Count) RebuildPegs();
        else LayoutPegs();

        if (settled)
        {
            _rebounding = false;
            _layout.Offset = _reboundTo;    // 精确落在端点上，不留浮点尾巴
            LayoutPegs();
            return true;
        }
        return false;
    }

    /// <summary>滚轮/拖绳/触摸板统一入口：偏移移 delta 步，动了才重建视口。</summary>
    public void ScrollBy(int delta)
    {
        if (_closed) return;
        // v0.3.2：整数条目步进改为按条目宽换算成连续像素，真正的滚动由 ScrollByPixels 接管。
        ScrollByPixels(delta * _layout.ItemWidth);
    }

    /// <summary>
    /// 滚动过渡：给整排相框一个短促的横向位移再弹回。
    /// 用一个独立的 spring，和条子本身的滑动弹簧互不干扰。
    /// 位移只写到 PegView 的 Canvas.Left，绳子完全不动。
    /// </summary>
    private void PlayScrollSlide(int direction)
    {
        _scrollSlide.JumpTo(direction * ScrollSlideDistance);
        _scrollSlide.Target = 0;
        _scrollSlideStart = Environment.TickCount64;
        StartTicking();
    }

    /// <summary>
    /// 把滚动位移 + 入场偏移写到每个相框的 Canvas.Left 上（叠在 LayoutPegs 算出的基础位置之上）。
    /// 只碰相框，不碰 Stage，也不碰绳子 —— 这是"绳子不跟着滚"的关键。
    /// </summary>
    private void ApplyScrollOffset(double offset)
    {
        foreach (var peg in _ordered)
        {
            var bodyWidth = peg.FrameBounds.Width;
            var bodyLeft = peg.CenterX - bodyWidth / 2;
            var padLeft = (peg.Width - bodyWidth) / 2;
            Canvas.SetLeft(peg, bodyLeft - padLeft + offset + peg.EnterOffset);
        }
    }

    /// <summary>
    /// 入场偏移逐帧收敛到 0（每帧衰减 55%），让滚动进来的相框有个短促的滑入，
    /// 而不是凭空闪现。返回 true 表示还有相框没到位（ticker 要继续跑）。
    /// </summary>
    private bool DecayEnterOffsets()
    {
        var any = false;
        foreach (var peg in _ordered)
        {
            if (Math.Abs(peg.EnterOffset) < 0.5) { peg.EnterOffset = 0; continue; }
            peg.EnterOffset *= 0.45;
            any = true;
        }
        return any;
    }

    /// <summary>当前鼠标在窗口内的 DIP 坐标是否落在允许滚动的绳带 y 范围。</summary>
    private bool IsInRopeBand(Point p) => p.Y >= RopeBandTop && p.Y <= RopeBandBottom;

    /// <summary>
    /// 全局滚轮钩子用：给定**物理屏幕坐标**，判断这次滚轮是否该由本窗口消费。
    ///
    /// 条子是 WS_EX_NOACTIVATE 窗口，收不到 WM_MOUSEWHEEL（系统发给前台窗口），
    /// 所以只能靠 WheelHook 截获后按坐标判断归属。命中条件：
    /// 1) 条子可见且已展开（收起时不该吞滚轮）；
    /// 2) 光标落在本窗口所在显示器的水平范围内；
    /// 3) 光标落在绳带那一条 y 带内（含当前滑动位移）。
    /// </summary>
    public bool HitTestWheel(int physicalX, int physicalY)
    {
        if (_closed || !IsVisible || !IsOpen) return false;

        var g = Geometry;
        var b = g.PhysicalBounds;
        if (physicalX < b.Left || physicalX >= b.Right) return false;

        // 物理 → 窗口内 DIP：先减去窗口原点，再除以缩放。
        var dipY = (physicalY - b.Top) / g.Scale - Slide.Y;

        // 绳带上下各留 2 DIP 容差，手感更宽容。
        return dipY >= RopeBandTop - 2 && dipY <= RopeBandBottom + 2;
    }

    /// <summary>全局滚轮钩子用：把一次滚轮转成本窗口的视口滚动。正增量=上滚=看更早的内容。</summary>
    public void TurnWheel(int delta)
    {
        ScrollBy(delta > 0 ? -1 : 1);
        Log.Debug($"滚轮滚动 viewOffset={_viewport.Offset}/{_store.Shots.Count}");
    }

    private void OnShelfMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _shelf.OnMouseWheel(e);
        Log.Debug($"滚轮滚动 viewOffset={_viewport.Offset}/{_store.Shots.Count}");
    }

    private void OnShelfPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        // 只在绳带命中时启动拖绳；点在相框上交给 PegView 自己的手势。
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.OriginalSource is PegView) return;   // 点 PegView 不抢它的手势
        var p = e.GetPosition(Root);
        if (!IsInRopeBand(p)) return;
        _shelf.OnDragStart(p);
    }

    private void OnShelfPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.OriginalSource is PegView) return;
        var p = e.GetPosition(Root);
        if (p.Y < RopeBandTop || p.Y > RopeBandBottom) { _shelf.OnDragEnd(); return; }
        _shelf.OnDragMove(p);
    }

    private void OnShelfPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Released) return;
        _shelf.OnDragEnd();
    }

    private void OnShelfManipulationStarting(object sender, ManipulationStartingEventArgs e)
    {
        // 触摸板两指平移只认横向。命中判定放 Delta 里按触点坐标做，starting 只定容器/模式。
        e.ManipulationContainer = Root;
        e.Mode = ManipulationModes.TranslateX;
        e.Handled = true;
    }

    private void OnShelfManipulationDelta(object sender, ManipulationDeltaEventArgs e)
    {
        // 仅在绳带命中时才滚（触点落根窗口内绳带 y 范围）。
        var origin = e.ManipulationOrigin;
        if (origin.Y < RopeBandTop || origin.Y > RopeBandBottom)
        {
            e.Handled = false;
            return;
        }
        _shelf.OnManipulationDelta(e.DeltaManipulation.Translation.X, e);
    }

    private void OnShelfManipulationCompleted(object sender, ManipulationCompletedEventArgs e)
    {
        _shelf.OnManipulationEnd();
    }

    // 点相框只做任务 9 的手势，绝不让条子抢前台/键盘焦点。
    private IntPtr NoActivateHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != NativeMethods.WM_MOUSEACTIVATE) return IntPtr.Zero;

        handled = true;
        return new IntPtr(NativeMethods.MA_NOACTIVATE);
    }
}

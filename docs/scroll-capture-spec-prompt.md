# 长截图（手动滚动 + 一键到底）实现提示词

> 用途：把这份文档整段交给 AI 编码助手，或作为自己的实现规格。
> 项目基线：Sillshot（窗拍），WPF + .NET 10（C#），Windows。
> 目标：在现有截图工具上增加"滚动长截图"子系统。

---

## 0. 给实现者的角色与总任务

你是接手 Sillshot 项目的 C#/WPF 工程师。项目是一个常驻托盘的截图工具：热键框选屏幕区域，截下来的图挂到屏幕顶部的"晾衣绳"上（`Shot` 对象，内含 `BitmapSource`）。

**你的任务**：新增一个滚动长截面子系统，实现两条互相接续的工作流：

1. **手动模式**：热键进入 → 框选区域 → 覆盖层变成"仅边框、中间穿透"的形态 → 用户自己滚滚轮/拖滚动条 → Sillshot 持续抓帧并自动拼接 → Enter 完成。
2. **自动模式**：在手动模式下按另一个键 → 从**当前已拼到的位置**继续 → Sillshot 自己用模拟滚轮把内容滚到底 → 一并拼完 → 自动结束。

最终产物是一张很高的一张图，**和普通截图同等对待**：作为 `Shot` 挂到绳上，可复制、拖出、另存、撤销。

---

## 1. 动手前必须读的现有代码

不要凭空写，先读这些文件，理解现有约定再动手：

| 文件 | 你要借鉴什么 |
|---|---|
| `src/Sillshot/Capture/ScreenCapture.cs` | `CaptureRegion(x,y,w,h)` 已是现成的小区域抓帧接口。注意它内部 `BitBlt` + `CreateBitmapSourceFromHBitmap`，每帧都新建 DC/位图，重复调用开销大——你要加一个零拷贝变体。 |
| `src/Sillshot/Capture/CaptureOverlay.xaml.cs` | 坐标约定：`_selection` 存**物理像素**，窗口几何与鼠标事件是 **DIP**，边界处乘除 `scale`。这个约定必须照搬，否则高 DPI 下选区错位。 |
| `src/Sillshot/Interop/NativeMethods.cs` | P/Invoke 集中在这里，新 API 也加到这个文件，保持单点管理。 |
| `src/Sillshot.Core/Shot.cs` | 截图的数据模型。`Kind`、`ApproxBytes`、`Seq` 的语义要遵守。 |
| `src/Sillshot/Line/PegView.xaml.cs`、`LineWindow.xaml.cs` | 相框如何渲染、如何进队、撤销栈怎么工作。 |
| `src/Sillshot.Core/AppSettings.cs`、`SettingsStore.cs` | 热键与配置怎么持久化。 |
| `src/Sillshot/Diagnostics/Log.cs` | 日志约定（`Log.Info/Debug/Error`）。 |

**现有约定（必须遵守）**：
- 物理像素 vs DIP 的换算只在边界做，内部一律物理像素。
- 抓屏异常一律抛 `InvalidOperationException` 并带 Win32 错误码，不要静默返回黑图。
- 每帧原始像素有上限（现有 `MaxFrameBytes = 160MB`），长截图同样要设上限。
- 所有 P/Invoke 放 `NativeMethods.cs`，不要在业务代码里散落 `DllImport`。

---

## 2. 模块划分（新建命名空间 `Sillshot.ScrollCapture`）

```
src/Sillshot/ScrollCapture/
├── ScrollCaptureController.cs   # 状态机：进入/手动/自动/结束/取消
├── ScrollOverlay.cs             # 四边框穿透覆盖层 + 工具条
├── FrameGrabber.cs              # 零拷贝抓帧（DIB Section）
├── BandProbe.cs                 # 横带采样 + 位移测量（用于收敛检测，比抓全帧快 5 倍）
├── Stitcher.cs                  # 拼接核心：两级 SAD 搜索、canvas 管理、失败判定
├── ScrollInjector.cs            # SendInput 滚轮注入 + 光标锁定/还原
└── AutoScrollDriver.cs          # 自动滚动主循环：注入 → 收敛检测 → 抓帧 → 拼 → 到底判定
```

**分层原则**：`Stitcher` 和 `FrameGrabber` 完全不知道 UI 和热键；`ScrollCaptureController` 负责串联。这样手动模式和自动模式共用同一套拼接内核，只是"谁来产生位移"不同。

---

## 3. 状态机

```
Idle
 └─(热键 Ctrl+Alt+L)→ Selecting      (复用现有框选交互)
     └─(拖出有效选区)→ Manual        (覆盖层切成穿透红框，开始连续抓帧+拼接)
         ├─(用户滚动)→ 持续拼接到 canvas
         ├─(按 A 键)→ Auto            (从当前 offset 接着拼)
         │   ├─(滚到底)→ Finishing
         │   └─(滚不动)→ 降级回 Manual（保留已拼内容 + Toast 提示）
         ├─(Enter)→ Finishing
         └─(Esc)→ Cancelled
Finishing → 生成一张 BitmapSource → Shot 入队 → 覆盖层关闭 → Idle
```

**关键点**：`Auto` 必须能接续 `Manual` 的 `canvas` 和 `offset`，不能重新开始。用户手动滚了半屏觉得烦、按 A，应该从当前位置无缝继续。

---

## 4. 热键与按键绑定

| 动作 | 默认键 | 说明 |
|---|---|---|
| 进入长截图 | `Ctrl+Alt+L` | 新增全局热键，可在设置窗修改。复用现有 `HotkeyService`，沿用"被占用则提示并回滚旧值"的行为。 |
| 一键到底 | `A` | 长图模式内有效（覆盖层持有键盘焦点）。 |
| 完成 | `Enter` | 结束并生成图。 |
| 取消 | `Esc` | 丢弃全部内容，不产生 `Shot`。 |

实现要点：
- `A` 键要能被覆盖层收到，所以覆盖层的**边框部分**必须可获得键盘焦点（见第 5 节：焦点由一个非穿透的小工具条窗口持有，而非穿透区域）。
- 设置项加入 `AppSettings`：长截图热键字符串，复用现有 `HotkeyGesture` 解析。

---

## 5. 覆盖层：为什么不能再用原来的全屏窗口

现有 `CaptureOverlay` 是全屏 topmost 且吃鼠标事件。**滚动长截图时它会挡住鼠标滚轮**，用户根本滚不动下面的窗口。

### 5.1 推荐实现：四个独立的边框小窗口

不要尝试用 `WS_EX_TRANSPARENT` 或 `SetWindowRgn` 做"整窗挖洞"。前者会让整个窗口连边框都穿透（工具条也一起失效），后者与 WPF 的 `AllowsTransparency=True`（分层窗口）组合时行为不稳定，容易在部分机器上失效。

**正确做法是让"中间根本没有窗口"**：创建 4 个细长的小 `Window`，分别贴在选区的上、下、左、右外侧，画成红色边框。

```
┌─────────── Top (高 2~3px) ───────────┐
│ Left │                        │ Right│
│(宽2~3)        (纯空白，           │(宽2~3)│
│      │         没有窗口)          │      │
└─────────── Bottom (高 2~3px) ────────┘
```

因为中间物理上没有窗口，鼠标事件天然落到下层程序，**不存在穿透失败的可能**。这比任何 hack 都可靠，代码量也更小。

每个边框窗口的属性：
```csharp
WindowStyle = WindowStyle.None;
AllowsTransparency = true;
Background = Brushes.Transparent;   // 或直接用 SolidColorBrush 画边框
ShowInTaskbar = false;
Topmost = true;
ResizeMode = ResizeMode.NoResize;
IsHitTestVisible = false;           // 边框本身也不要吃鼠标
```
再加 `WS_EX_TOOLWINDOW`（不列进 Alt+Tab），**不要**加 `WS_EX_NOACTIVATE`（工具条要靠键盘焦点收 Esc/A/Enter）。

统一由一个 `ScrollOverlay` 类管理这 4+1 个窗口的创建、定位、销毁，对外只暴露 `Show(Int32Rect rectPx, double scale)` / `Close()`。

### 5.2 工具条（提供按键与状态反馈）

放在选区**外侧上方**（若上方空间不足则放内侧顶部，但要注意别挡住重要内容）。它是一个普通的不透明小窗口，**不属于穿透区**，由它持有键盘焦点：

- 显示：已拼高度（如 `已拼 1840px`）、已抓帧数；
- 按钮：`A 一键到底` / `Enter 完成` / `Esc 取消`；
- 自动模式运行时显示进度（`滚到 3/…`）与可中止按钮。

工具条不要参与截图（抓帧只抓选区矩形，天然不包含它）。

### 5.3 多屏与 DPI

- 长截图**限定单屏**：选区必须完整落在同一个显示器内，否则缩放比例不一致无法对齐。框选时检测并提示"长截图需要在单块屏幕内"。
- 覆盖层定位沿用现有约定：`Left = rectPx.X / scale`，`Width = rectPx.Width / scale`。

---

## 6. 抓帧：零拷贝实现（性能关键）

现有 `CaptureRegion` 每帧都 `CreateCompatibleDC` + `CreateCompatibleBitmap` + `CreateBitmapSourceFromHBitmap`，在 15fps 连续抓帧时开销明显。

**新增零拷贝变体**（加到 `ScreenCapture` 或 `FrameGrabber`）：

```csharp
/// 复用同一个 DIB Section，BitBlt 后直接读内存，避免每帧创建位图与 WIC 转换。
public sealed class FrameGrabber : IDisposable
{
    private IntPtr _memDc, _dib, _old;
    private readonly int _w, _h;
    private byte[] _buffer;   // BGRA32, 长度 _w * _h * 4

    public FrameGrabber(int x, int y, int w, int h) { /* CreateDIBSection, SelectObject */ }

    /// 抓一帧到内部 buffer，返回 (buffer, 变化计数)。调用方不得持有 buffer 跨帧。
    public ReadOnlySpan<byte> Grab();   // 内部 BitBlt(SRCCOPY | CAPTUREBLT)
    public void Dispose();              // 还原 SelectObject, DeleteObject, DeleteDC
}
```

要点：
- `CreateDIBSection` 用 `BITMAPINFO` 指定 `BI_RGB`、32bpp、top-down（`biHeight = -h`），这样内存布局与 `BitmapSource` 的 BGRA32 一致，可直接 `new WriteableBitmap(...).WritePixels(...)`，无需转换。
- `BitBlt` 必须带 `CAPTUREBLT`，否则拿不到分层窗口（含 DWM 合成的程序）的内容。
- 异常处理照现有风格：任一 Win32 调用失败抛 `InvalidOperationException` 带 `Marshal.GetLastWin32Error()`。
- **不要在多线程里共用同一个 `FrameGrabber`**——GDI DC 不是线程安全的。若做抓帧/拼接流水线，每线程一个实例。

---

## 7. 横带采样 `BandProbe`（收敛检测专用）

自动滚动时，如果每 16ms 抓一整帧来判"画面还在动没"，成本太高。

**做法**：只抓选区中上部一条横带（宽 = 选区宽，高 64px，位置取选区顶端下方约 1/4 处）。

```csharp
// 从整幅 byte[] 中抽取一行横带（宽 W，高 64）的灰度投影
static void GrayProfile(ReadOnlySpan<byte> bgra, int W, int H, int bandTopPx,
                        Span<byte> outProfile)  // outProfile 长度 = 64
{
    // 对横带每一行求灰度均值（BT.601: 0.299R + 0.587G + 0.114B）
}
```

然后对相邻两次采样的 profile 做 1D 互相关，得到位移增量。64 个采样点做全搜索，成本可忽略（微秒级）。

**用 profile 而不是原图的原因**：垂直滚动时整行同步平移，行投影已足够定出 dy，且对单行内的噪声天然不敏感。

---

## 8. 拼接核心 `Stitcher`

### 8.1 数据结构

不要用 `BitmapSource` 反复拼接（每次都全图重绘，O(n²)）。用**可增长的 BGRA 缓冲区**：

```csharp
private byte[] _canvas;        // 容量增长（翻倍扩容）
private int _canvasCapacityH;  // 当前可容纳的行数
private int _contentH;         // 已确定的实际内容高度
private int _offset;           // 当前视图顶端在 canvas 坐标中的 y
```

### 8.2 两帧求位移（核心算法）

输入：上一帧 `A`（W×H）、当前帧 `B`（W×H），均为 BGRA32。
输出：`dy`（内容相对上移的像素数，>0 表示向下滚动）+ `score`（归一化平均绝对差）。

```
搜索区间：
    minShift = max(4, (int)(H * 0.05))      // 低于这个位移视为"没滚"，不参与匹配
    maxShift = H - (int)(H * 0.20)          // 至少保留 20% 重叠，否则无法可信匹配

第一步 粗搜索（1/8 降采样）
    把 A、B 各按 8x8 块平均降到 W/8 × H/8
    只取横向 [0.1W, 0.9W] 区间（排除左右边缘的滚动条、浮动元素）
    for dy8 in [minShift/8 .. maxShift/8]:
        sad = Σ|A8(x,dy8+y) - B8(x,y)|                // 仅重叠区
        score8 = sad / (重叠像素数)
        记录最小值 score8_min 与对应 dy8

第二步 精修（原分辨率 ±8px）
    for dy in [dy8*8-8 .. dy8*8+8] ∩ [minShift..maxShift]:
        同样算法算 score（只用重叠区的中间 80% 列）
        取最小 score 对应的 dy

判定：
    score <= 0.012 级（即平均差 < 3 个灰度级，0~255 归一化）→ 接受
    否则 → 返回 FAILED，见 8.4
```

**为什么必须设 `minShift`**：`dy = 0` 时两帧完全相同，score 恒为 0，会成为伪最优解。真实场景中"没滚动"由第 9 节的变化检测先排除，拼接阶段只在 `dy ≥ minShift` 里找解。

**为什么只取中间 80% 列**：滚动条、固定侧边栏、浮动按钮都在边缘；它们是"不动的"，参与匹配会严重污染位移估计（这正是多数工具拼出撕裂长图的原因）。

### 8.3 贴帧到 canvas

```
if (dy > 0):                                  // 向下滚动，新内容出现在底部
    int newTop = _offset + dy;
    int neededH = newTop + H;
    if (neededH > _contentH):
        // 只有 [_contentH, neededH) 这段是新增内容
        copy B[:, _contentH - newTop : H] → canvas[_contentH : neededH]
        _contentH = neededH;
    _offset = newTop;

if (dy < 0):                                  // 往回滚：只移动视图，绝不缩短
    _offset = _offset + dy;                   // dy 为负
    _offset = max(0, _offset);
    // 注意：_contentH 保持不变。往回滚再滚回去，已拼的内容不会重复也不会丢失。
```

**这条"回滚不缩短"规则是 jietuba 的关键设计**：用户往回滚只是重新定位，不破坏已确认的内容。这样他可以在拼到一半时回滚检查，再继续滚，不会重复拼接。

### 8.4 匹配失败的处理（重要）

**绝对不要硬拼。** 一次跳动过大、重叠区对不上时，强行拼接会产出错位/撕裂的长图，而且用户很难发现哪里错了。

失败时：
- 丢弃这一帧，`_offset` 不变；
- 在工具条上提示「这帧对不上，请往回滚一点再继续」；
- 记录日志（含 score 与搜索区间），便于排查是哪个程序的问题。

### 8.5 上限保护

- 总高度上限：`Math.Min(16384, 100_000_000 / W)`。超过即停止并提示「长图已达上限，已保存当前部分」。
- 内存上限：`_canvas` 容量达到 `MaxFrameBytes`（沿用现有 160MB 常量）时同样停止。
- 理由：WPF 的 `BitmapSource` 单边尺寸有实际限制，且 1920×50000 的 BGRA 缓冲已约 384MB，必须提前止住而不是等 OOM。

### 8.6 生成最终图像

```csharp
var bmp = new WriteableBitmap(W, _contentH, 96, 96, PixelFormats.Bgra32, null);
bmp.WritePixels(new Int32Rect(0, 0, W, _contentH), _canvas, W * 4, 0);
bmp.Freeze();
```

`Freeze()` 必调——冻结后才能跨线程安全使用，且 WPF 会把它移到更高效的存储。

---

## 9. 自动滚动驱动 `AutoScrollDriver`

### 9.1 光标接管

`SendInput` 的滚轮消息投给**光标下的窗口**，所以必须先把光标移到选区内，且选区下的窗口必须是前台窗口。

```csharp
// 进入自动模式时
var saved = new POINT(); GetCursorPos(out saved);      // 记录原位置
SetCursorPos(centerX, centerY);                        // 移到选区中心（屏幕坐标）
ShowCursor(false);                                     // 注意：这是引用计数，必须成对调用
// ... 滚动循环 ...
ShowCursor(true);                                      // 还原
SetCursorPos(saved.X, saved.Y);                        // 还原位置
```

**必须用 `try/finally` 包住整个循环**，否则一旦中途抛异常，光标会永远隐藏——这是极其糟糕的用户体验，务必写对。

另外进入自动模式前检查：选区中心点下的窗口是不是前台窗口；不是则先 `SetForegroundWindow`，若失败（前台锁定）则直接降级并提示。

### 9.2 注入滚轮

```csharp
const int WHEEL_DELTA = 120;

static void SendWheel(int notches)   // 正数向上，负数向下
{
    var inputs = new INPUT[Math.Abs(notches)];   // 或一次发一个大 mouseData
    for (...) {
        inputs[i].type = INPUT_MOUSE;
        inputs[i].mi.dwFlags = MOUSEEVENTF_WHEEL;
        inputs[i].mi.mouseData = (uint)(Math.Sign(notches) * WHEEL_DELTA);
    }
    SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
}
```

要点：
- **一次 `SendInput` 发多个 delta** 比循环调用更接近真实滚轮且更快（系统会合并处理）。
- 向下滚 = `-WHEEL_DELTA`。
- `INPUT` 结构体大小在 x64 是 40 字节，必须用 `Marshal.SizeOf<INPUT>()`，写死 28 会失败（这是经典坑）。

### 9.3 主循环（收敛检测 + 自适应步长 + 到底判定）

```
step = H * 0.70                    // 初始：保证 30% 重叠
while (true):
    SendWheel(-(step / lineHeight))        // lineHeight 默认 = 3 行/格 → 见参数表
    收敛等待：
        deadline = now + 600ms
        prev = BandProbe.grab()
        stableCount = 0
        while (now < deadline):
            sleep 16ms
            cur = BandProbe.grab()
            delta = 1D_correlate(prev, cur)
            if (abs(delta) < 1): stableCount++ else stableCount = 0
            if (stableCount >= 2): break        // 连续 2 次几乎不动 → 滚完了
            prev = cur
    抓整帧 B → Stitcher.Append(B) → 得到 dy 或 FAILED

    如果 FAILED（对不上）：
        // 可能是跳太快，缩小步长重试一次
        step = max(step * 0.6, H * 0.3); continue;

    如果 dy ≈ 0（< 3px），连续 2 轮：
        → 判定"到底了" → Finishing

    如果 dy ≈ 0 且画面对比也无变化（整帧差异 < 阈值），连续 2 轮：
        → 判定"这个窗口不响应自动滚动" → 降级回 Manual

    自适应步长：
        gap = H - dy                              // 当前实际重叠
        目标 gap = H * 0.30
        step = clamp(step + (gap - H*0.30) * 1.5, H*0.25, H*0.85)
        // gap 太大（滚得太少）→ 加大 step；gap 太小（重叠不够）→ 减小 step
```

### 9.4 三种误判对策（必须实现）

| 误判 | 现象 | 对策 |
|---|---|---|
| **加载慢** | 滚下去后内容还在渲染，画面暂时不动 → 误判到底 | 收敛检测要求**连续 2 次稳定**，且"到底"要求**连续 2 轮 dy≈0**，两次机会 |
| **惯性滚动** | 滚轮触发平滑动画，抓到的帧是过渡态 → 撕裂 | 收敛检测**只抓稳定后的整帧**（`stableCount >= 2` 才抓），过渡帧根本不进拼接 |
| **到底回弹** | 滚到底回弹几像素 → 误判还在滚 | 位移方向与预期相反且 `|dy| < 4px` 时忽略，不计入"到底"判据 |

### 9.5 降级兜底（这条比什么都重要）

**必须假定存在滚不动的程序**（自绘控件、被远程桌面/沙盒限制、某些游戏前端）。

检测到"发滚轮后画面完全无变化"连续 2 轮时：
1. 立即停止自动循环；
2. **保留已经拼好的 canvas**，`_offset`/`_contentH` 原样不动；
3. 弹 Toast：「这个窗口不响应自动滚动，已切回手动，请自己滚完按 Enter」；
4. 状态机回到 `Manual`，覆盖层恢复穿透红框。

这样用户不会得到"只截到一屏"的烂结果，而是**无缝接手**。这是相比 ShareX 的核心改进点（[ShareX 至今只有自动模式，手动模式仍未合并](https://github.com/ShareX/ShareX/issues/8896)）。

---

## 10. 手动模式实现

手动模式比自动简单得多——用户自己滚，代码只需要**持续抓帧并尝试拼接**：

```
在 Manual 状态下，用 DispatcherTimer（16~30ms）循环：
    抓横带 → 与上次比较
    如果变化量 < 1px 且距上次成功拼接 < 100ms → 跳过（避免刷屏式重复计算）
    如果变化量 >= minShift → 抓整帧 → Stitcher.Append()
    工具条刷新"已拼 xxx px"
```

注意：
- 手动模式下**不要**给用户"必须停下才能拼"的感觉——持续抓帧即可，拼接成功就更新预览。
- 每次拼接成功后更新工具条的已拼高度，这是用户唯一的反馈来源。
- 抓帧与拼接都在 UI 线程会导致滚动卡顿，建议把 `Stitcher.Append` 放到单独的 STA 工作线程，用 `ConcurrentQueue` 传递帧（队列深度 2，满了就丢最旧的一帧——实时性优先于完整性，反正用户还会继续滚）。

---

## 11. 落地到现有长图链路

完成后生成的 `BitmapSource` 必须和普通截图走同一条路：

```csharp
var shot = new Shot {
    Image = stitchedBitmap,     // 已 Freeze
    CreatedAt = DateTime.Now,
    Kind = ShotKind.Image
};
ShotStore.Add(shot);            // 与普通截图相同的入队 API
```

检查清单（实现时逐条确认）：
- [ ] `Shot.ApproxBytes` 按实际像素格式计算，长图会很大，会加速内存预算淘汰——**确认这是预期行为**，或给长图单独放宽预算。
- [ ] `PegView` 显示长图会缩成极窄一条。确认不崩、不变形；建议给超长图一个不同的渲染分支（等比缩放 + 顶部对齐）。
- [ ] 撤销栈行为：长图与普通截图一致，能被 ↺ 恢复。
- [ ] 拖出到 Explorer / 另存为：长图走现有 `ShotDragService`，确认 PNG 编码器能处理大尺寸（WPF 的 PngBitmapEncoder 支持，但超 16384 高度可能失败——与 8.5 的上限呼应）。

---

## 12. 参数表（全部做成可配置常量，先写在 `ScrollCaptureOptions`）

| 参数 | 默认值 | 作用 |
|---|---|---|
| `MinShiftPx` | `max(4, H*0.05)` | 低于此位移视为未滚动 |
| `MinOverlapRatio` | `0.20` | 拼接所需最小重叠比例 |
| `MaxShiftRatio` | `0.80` | 单次最大可识别位移（H 的比例） |
| `ScoreThreshold` | `0.012` | 归一化平均差的接受阈值 |
| `CoarseDownsample` | `8` | 粗搜索降采样倍率 |
| `FineSearchRadius` | `8` | 精修搜索半径（原分辨率） |
| `StableEpsilonPx` | `1` | 收敛判定的位移门限 |
| `StableSampleMs` | `16` | 收敛检测采样间隔 |
| `ConvergeTimeoutMs` | `600` | 单轮收敛等待上限 |
| `StableCountRequired` | `2` | 连续稳定次数 |
| `InitialStepRatio` | `0.70` | 初始滚动步长占视口高度比例 |
| `TargetOverlapRatio` | `0.30` | 自适应步长的目标重叠 |
| `EndOfContentDyPx` | `3` | 判定"到底"的位移门限 |
| `EndRoundsRequired` | `2` | 连续多少轮才判到底 |
| `WheelGain` | `1.5` | 自适应步长修正系数 |
| `MaxCanvasHeight` | `min(16384, 100_000_000 / W)` | 长图高度上限 |
| `TimerIntervalMs` | `20` | 手动模式抓帧间隔 |

---

## 13. 测试要求

**单元测试（不需要真实桌面）**：
- `Stitcher`：给定人工构造的两帧（已知 dy、带噪声），断言求出的 dy 误差 ≤ 1px。
- `Stitcher`：dy=0 时不得返回最优解（验证 `minShift` 生效）。
- `Stitcher`：回滚（dy<0）后 `_contentH` 不变、`_offset` 正确。
- `Stitcher`：score 超阈时必须返回 FAILED，不得贴帧。
- `Stitcher`：达到 `MaxCanvasHeight` 时停止并返回明确状态。
- 横带 1D 互相关：对已知位移的合成数据断言正确。

**集成测试（需真实桌面，参照现有 `*_desktop` 测试的命名约定）**：
- 打开一个已知长度的可滚动窗口（例如自造一个长 WPF 列表窗口），跑自动滚动，断言最终高度落在预期范围（±10%）。
- 对**不可滚动**的窗口（静态图片看图程序）跑自动模式，断言触发降级、`_contentH` 未变。
- 手动 + 自动接续：先手动拼若干帧，再按 A，断言总高度是"手动部分 + 自动部分"而不是重新开始。

**必须手工验证的场景**：
- 125% / 150% DPI 下选区不偏移。
- 双屏混合 DPI 下给出"需单屏"的提示。
- 自动滚动中途按 Esc，光标必须恢复显示且位置还原（`try/finally` 生效）。
- 长图挂到绳上后单击复制，粘贴到画图/微信能正常显示。

---

## 14. 建议的提交顺序（每步可独立验证）

1. **`FrameGrabber`**（零拷贝抓帧）+ 单测：连续抓 100 帧无句柄泄漏（用任务管理器/`GDIView` 观察）。
2. **`BandProbe`** + `Stitcher` 纯算法 + 单测（用合成帧，不碰屏幕）。
3. **`ScrollOverlay`**（4 边框 + 工具条）+ 热键：能进能出，Esc 能取消，什么都不拼。
4. **手动模式**接入 `Stitcher`：接上真实抓帧，能拼出手动长图。
5. **落地链路**：生成 `BitmapSource` → `Shot` → 挂绳，跑通全链路。
6. **`ScrollInjector`**（SendInput + 光标接管），先做一个"按 A 滚一屏就停"的最小版本验证注入有效性。
7. **`AutoScrollDriver`** 完整循环：收敛检测、自适应步长、到底判定。
8. **降级兜底** + 三种误判对策。
9. 性能调优（流水线并行、参数标定）。

---

## 15. 明确不做（YAGNI）

- **不做横向滚动**（左右拼接）。需求是"上下滚动"，横向会引入 2D 搜索，复杂度翻倍，先不做。
- **不做 DXGI Desktop Duplication**。GDI 已够用；DXGI 要处理显示器热插拔时的资源重建，代码量约三倍。HDR 偏灰是既有已知限制，不在本次范围。
- **不做 OpenCV / 特征点匹配**。纯平移场景用两级 SAD 足够，引入原生依赖会破坏单文件发布。
- **不做自动模式下的"边滚边实时预览长图"**。工具条只显示数字进度，最终图在结束时生成。
- **不做长图的分段保存**（超上限时切成多张）。超限就停止并保存现有部分。

---

## 16. 交给 AI 时的开场话术（可直接粘贴）

> 请在 Sillshot（WPF/.NET 10/C#，路径 `sillshot/`）项目中实现"滚动长截图"子系统。
> 完整规格见 `sillshot/docs/scroll-capture-spec-prompt.md`，请严格按它执行。
>
> 先做第 14 节的第 1~3 步（FrameGrabber、BandProbe/Stitcher 算法与单测、ScrollOverlay 与热键），
> 做完停下来让我验证，不要一次性把自动滚动也写完。
>
> 约束：
> - 先读 `Capture/ScreenCapture.cs`、`Capture/CaptureOverlay.xaml.cs`、`Interop/NativeMethods.cs`、
>   `Core/Shot.cs`，遵循现有的物理像素/DIP 换算约定与异常风格；
> - 所有 P/Invoke 加进 `NativeMethods.cs`；
> - 每步都要有可运行的验证方式，不要只说"应该没问题"。

# Sillshot v0.4.0 实现计划：长截图 + 编辑缩放

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development
> (recommended) or superpowers:executing-plans to implement this plan task-by-task.
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在 Sillshot 上加「滚动长截图」子系统（手动拼接 + 一键到底自动滚动），
并把编辑器确认后输出的图片缩小到 70%；版本 v0.4.0。

**Architecture:** 新增 `Sillshot.ScrollCapture` 命名空间，纯算法（`Stitcher`/`BandProbe`）
与 Win32 交互（`FrameGrabber`/`ScrollInjector`）分离，`ScrollCaptureController` 串起状态机。
覆盖层不用全屏窗口，而用「四边框小窗 + 工具条」，中间物理上无窗口，鼠标天然穿透。

**Tech Stack:** .NET 10 / WPF / C# 10、xUnit、Win32（GDI BitBlt、SendInput）。

**Spec:** `docs/scroll-capture-spec-prompt.md`（512 行，本计划以其为准；冲突时以它为准）

## Global Constraints

- `TargetFramework` 保持 `net10.0-windows10.0.26100.0`（OCR 需要，勿改回）。
- 零第三方运行时依赖。不引入 OpenCV / DXGI Desktop Duplication。
- 物理像素 vs DIP 换算**只在边界做**，内部一律物理像素（见 `CaptureOverlay.xaml.cs` 顶部注释）。
- 抓屏失败一律抛 `InvalidOperationException` 并带 `Marshal.GetLastWin32Error()`，**不得静默返回黑图**。
- 所有 P/Invoke 加进 `src/Sillshot/Interop/NativeMethods.cs`，不在业务代码散落 `DllImport`。
- 长截图**限定单屏**：选区必须完整落在一个显示器内，否则提示并拒绝。
- 长图高度上限 `min(16384, 100_000_000 / W)`；内存沿用 `MaxFrameBytes = 160MB`。
- `BitmapSource` 生成后必须 `Freeze()`。
- 中文 UI 文案与注释；标识符英文。
- 编辑器缩放：确认后输出位图宽高各乘 **0.70**。

---

### Task 1: FrameGrabber（零拷贝抓帧）

**Files:**
- Create: `src/Sillshot/ScrollCapture/FrameGrabber.cs`
- Modify: `src/Sillshot/Interop/NativeMethods.cs`（加 `CreateDIBSection`、`BITMAPINFO`、`BITMAPINFOHEADER`）
- Test: 无单测（需要真实屏幕），改为「连续抓 100 帧不泄漏」的手工验证 + 一个构造/参数校验单测

**Interfaces — Produces:**
- `FrameGrabber(int x, int y, int w, int h)` — 物理像素坐标
- `ReadOnlySpan<byte> Grab()` — BGRA32，长度 `w*h*4`；**调用方不得跨帧持有**
- `int Width`、`int Height`
- `void Dispose()`

- [ ] **Step 1: 加 P/Invoke**

在 `NativeMethods.cs` 追加：

```csharp
[StructLayout(LayoutKind.Sequential)]
public struct BITMAPINFOHEADER
{
    public uint biSize;
    public int biWidth;
    public int biHeight;      // 负数 = top-down
    public ushort biPlanes;
    public ushort biBitCount;
    public uint biCompression;
    public uint biSizeImage;
    public int biXPelsPerMeter;
    public int biYPelsPerMeter;
    public uint biClrUsed;
    public uint biClrImportant;
}

[StructLayout(LayoutKind.Sequential)]
public struct BITMAPINFO
{
    public BITMAPINFOHEADER bmiHeader;
    // biBitCount=32 且 BI_RGB 时不需要调色板，但结构上要占位。
    public uint bmiColors;
}

public const uint BI_RGB = 0;
public const uint DIB_RGB_COLORS = 0;

[DllImport("gdi32.dll", SetLastError = true)]
public static extern IntPtr CreateDIBSection(
    IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);
```

- [ ] **Step 2: 写构造参数校验的失败测试**

`tests/Sillshot.Core.Tests/FrameGrabberTests.cs`（只测参数校验，构造失败不碰真屏幕）：

```csharp
// FrameGrabber 在 Sillshot（非 Core）项目里，测试项目引用不到。
// 因此本任务把"尺寸必须为正"的校验逻辑抽到 Core 的纯函数，单测它。
```

实际做法：在 `src/Sillshot.Core/ScrollCapture/ScrollGeometry.cs` 新建纯函数：

```csharp
public static class ScrollGeometry
{
    /// <summary>抓帧尺寸必须为正；否则抛。</summary>
    public static void ValidateFrameSize(int w, int h)
    {
        if (w <= 0 || h <= 0)
            throw new ArgumentOutOfRangeException(nameof(w), $"帧尺寸无效：{w}x{h}");
    }
}
```

测试：

```csharp
using Sillshot.Core.ScrollCapture;
using Xunit;

public class ScrollGeometryTests
{
    [Theory]
    [InlineData(0, 100)]
    [InlineData(100, 0)]
    [InlineData(-5, 50)]
    public void RejectsNonPositiveSizes(int w, int h)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ScrollGeometry.ValidateFrameSize(w, h));
    }

    [Fact]
    public void AcceptsPositiveSizes()
    {
        ScrollGeometry.ValidateFrameSize(1920, 1080);   // 不抛即通过
    }
}
```

- [ ] **Step 3: 跑测试确认失败**

```powershell
$dst = Join-Path $env:TEMP 'sillshot-test'
if (Test-Path $dst) { Remove-Item $dst -Recurse -Force }
robocopy 'D:\Microsoft\Documents\deepseek-harness\default-workspace\sillshot' $dst /E /XD bin obj .git .superpowers dist dist-sc /NFL /NDL /NJH /NJS /NP | Out-Null
Push-Location $dst; dotnet test tests\Sillshot.Core.Tests\Sillshot.Core.Tests.csproj -c Debug; Pop-Location
```

Expected: 编译失败，找不到 `ScrollGeometry`。

- [ ] **Step 4: 实现 ScrollGeometry + FrameGrabber**

`ScrollGeometry.cs` 如 Step 2。

`FrameGrabber.cs`（要点：`biHeight = -h` 使内存 top-down，与 BGRA32 一致）：

```csharp
namespace Sillshot.ScrollCapture;

using System.Runtime.InteropServices;
using Sillshot.Diagnostics;
using Sillshot.Interop;

public sealed class FrameGrabber : IDisposable
{
    private IntPtr _screenDc;
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _old;
    private IntPtr _bits;
    private readonly int _w, _h;
    private readonly byte[] _buffer;
    private bool _disposed;

    public FrameGrabber(int x, int y, int w, int h)
    {
        // 位置要记住，Grab 每帧 BitBlt 到这里
        _x = x; _y = y;
        Sillshot.Core.ScrollCapture.ScrollGeometry.ValidateFrameSize(w, h);
        ...
    }

    public ReadOnlySpan<byte> Grab() { /* BitBlt + Marshal.Copy from _bits */ }
    public void Dispose() { /* SelectObject 还原、DeleteObject、DeleteDC、ReleaseDC */ }
}
```

（完整实现见 Task 说明末的代码块。）

- [ ] **Step 5: 手工验证不泄漏**

写一个 `%TEMP%` 探针：连续 `Grab()` 100 次，用 `GetGuiResources` 对比前后的 GDI 对象数。

- [ ] **Step 6: Commit** `feat: zero-copy frame grabber for scroll capture`

---

### Task 2: BandProbe + Stitcher 纯算法

**Files:**
- Create: `src/Sillshot.Core/ScrollCapture/BandProbe.cs`（纯 1D 互相关）
- Create: `src/Sillshot.Core/ScrollCapture/Stitcher.cs`（两级 SAD + canvas）
- Test: `tests/Sillshot.Core.Tests/BandProbeTests.cs`、`StitcherTests.cs`

**Interfaces — Produces:**
- `BandProbe.GrayProfile(ReadOnlySpan<byte> bgra, int w, int h, int bandTop, Span<byte> outProfile)` — 行灰度均值
- `BandProbe.Correlate(ReadOnlySpan<byte> prev, ReadOnlySpan<byte> cur, int maxShift)` → `int dy`
- `Stitcher(int width, ScrollCaptureOptions opts)`
- `Stitcher.Append(ReadOnlySpan<byte> frame)` → `StitchResult`
- `StitchResult { Status Status; int Dy; double Score; int ContentHeight; }`
- `Stitcher.ToBitmap()` → `BitmapSource`

**这是本计划的核心**，必须用合成帧单测，不碰真实屏幕。

- [ ] **Step 1: 写失败测试（合成帧）**

```csharp
using Sillshot.Core.ScrollCapture;
using Xunit;

public class StitcherTests
{
    // 造一张 W x H 的 BGRA 图，内容 = 每行一个确定的灰度（便于精确位移）
    private static byte[] Frame(int w, int h, int startRow)
    {
        var b = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var v = (byte)((startRow + y) % 251);   // 251 质数，避免周期性混淆
                var i = (y * w + x) * 4;
                b[i] = v; b[i + 1] = v; b[i + 2] = v; b[i + 3] = 255;
            }
        return b;
    }

    [Theory]
    [InlineData(40)]   // 已知位移
    [InlineData(120)]
    public void DetectsKnownShift(int dy)
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        var r = st.Append(Frame(w, h, dy));
        Assert.Equal(StitchStatus.Ok, r.Status);
        Assert.InRange(r.Dy, dy - 1, dy + 1);
    }

    [Fact]
    public void ZeroShiftIsNotAccepted()
    {
        // 同一帧重复 append：dy=0 不得被当作有效拼接（minShift 生效）
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        var r = st.Append(Frame(w, h, 0));
        Assert.Equal(StitchStatus.NoShift, r.Status);
    }

    [Fact]
    public void ScrollBackDoesNotShrinkContent()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        st.Append(Frame(w, h, 100));
        var tall = st.ContentHeight;
        st.Append(Frame(w, h, 0));        // 往回滚
        Assert.Equal(tall, st.ContentHeight);
    }

    [Fact]
    public void MismatchedFrameReturnsFailed()
    {
        var w = 200; var h = 400;
        var st = new Stitcher(w, new ScrollCaptureOptions());
        st.Append(Frame(w, h, 0));
        // 完全无规律的噪声帧，应匹配失败
        var noise = new byte[w * h * 4];
        var rnd = new Random(1);
        for (var i = 0; i < noise.Length; i++) noise[i] = (byte)rnd.Next(256);
        var r = st.Append(noise);
        Assert.Equal(StitchStatus.Failed, r.Status);
    }

    [Fact]
    public void StopsAtMaxHeight()
    {
        var opts = new ScrollCaptureOptions { MaxCanvasHeight = 300 };
        var w = 200; var h = 400;
        var st = new Stitcher(w, opts);
        st.Append(Frame(w, h, 0));
        var r = st.Append(Frame(w, h, 100));
        Assert.Equal(StitchStatus.HeightLimit, r.Status);
    }
}

public class BandProbeTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(-7)]
    public void CorrelateFindsKnownShift(int dy)
    {
        // 造两条 profile：cur 是 prev 平移 dy 后的结果
        var w = 64;
        var prev = new byte[64];
        for (var i = 0; i < 64; i++) prev[i] = (byte)((i * 7) % 251);
        var cur = new byte[64];
        for (var i = 0; i < 64; i++)
        {
            var src = i - dy;
            cur[i] = src >= 0 && src < 64 ? prev[src] : (byte)128;
        }
        var got = BandProbe.Correlate(prev, cur, 16);
        Assert.InRange(got, dy - 1, dy + 1);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Expected: 找不到 `Stitcher` / `BandProbe` / `ScrollCaptureOptions`。

- [ ] **Step 3: 实现 ScrollCaptureOptions（参数表）**

`src/Sillshot.Core/ScrollCapture/ScrollCaptureOptions.cs`，字段与规格 §12 一一对应：

```csharp
public sealed class ScrollCaptureOptions
{
    public int MinShiftPx = 4;               // 实际用 max(4, H*0.05)
    public double MinShiftRatio = 0.05;
    public double MinOverlapRatio = 0.20;
    public double MaxShiftRatio = 0.80;
    public double ScoreThreshold = 0.012;
    public int CoarseDownsample = 8;
    public int FineSearchRadius = 8;
    public int StableEpsilonPx = 1;
    public int StableSampleMs = 16;
    public int ConvergeTimeoutMs = 600;
    public int StableCountRequired = 2;
    public double InitialStepRatio = 0.70;
    public double TargetOverlapRatio = 0.30;
    public int EndOfContentDyPx = 3;
    public int EndRoundsRequired = 2;
    public double WheelGain = 1.5;
    public int MaxCanvasHeight = 16384;
    public int TimerIntervalMs = 20;
    public long MaxCanvasBytes = 160L * 1024 * 1024;
}
```

- [ ] **Step 4: 实现 BandProbe**

灰度公式 BT.601；`Correlate` 用 SAD 全搜索，只搜 `[-maxShift, maxShift]`。

- [ ] **Step 5: 实现 Stitcher**

按规格 §8.2 的两级搜索：粗搜索 8×8 降采样 + 只取中间 80% 列；精修 ±8px。

**必须遵守的三条**：
1. `minShift` 生效：`dy=0` 时返回 `NoShift`，不当最优解。
2. 回滚（`dy<0`）只改 `_offset`，**绝不缩短 `_contentH`**。
3. `score > threshold` → `Failed`，**不贴帧**。

- [ ] **Step 6: 跑测试确认通过**

- [ ] **Step 7: Commit** `feat: band probe and stitcher core`

---

### Task 3: ScrollOverlay（四边框 + 工具条）、热键、状态机骨架

**Files:**
- Create: `src/Sillshot/ScrollCapture/ScrollOverlay.cs`
- Create: `src/Sillshot/ScrollCapture/ScrollCaptureController.cs`
- Modify: `src/Sillshot.Core/AppSettings.cs`（加 `HotkeyScrollCapture`）
- Modify: `src/Sillshot/App.xaml.cs`（注册热键、接线）
- Modify: `src/Sillshot/Interop/NativeMethods.cs`（`SetWindowLongPtr` 已有）

**Interfaces — Produces:**
- `ScrollOverlay.Show(Int32Rect rectPx, double scale)` / `Close()`
- `ScrollOverlay.UpdateStatus(string text)`
- `ScrollCaptureController.Start()` — 进入长截图流程

- [ ] **Step 1: AppSettings 加热键字段**

```csharp
public string HotkeyScrollCapture { get; set; } = "Ctrl+Alt+L";
```

- [ ] **Step 2: 实现 ScrollOverlay（5 个窗口）**

4 个边框窗 + 1 个工具条窗。中间**没有窗口**（这是穿透可靠的关键，规格 §5.1）。

每个窗口：`WindowStyle.None`、`AllowsTransparency=true`、`Background=Transparent`、
`ShowInTaskbar=false`、`Topmost=true`、`ResizeMode.NoResize`。
边框窗加 `IsHitTestVisible=false`；全部加 `WS_EX_TOOLWINDOW`（**不加** `WS_EX_NOACTIVATE`）。

- [ ] **Step 3: 工具条持有键盘焦点**

显示：`已拼 N px`、帧数；按钮 `A 一键到底` / `Enter 完成` / `Esc 取消`。
键盘：`A`/`Enter`/`Esc` 在 `PreviewKeyDown` 里分发（本任务只接 Enter/Esc，A 留到 Task 6）。

- [ ] **Step 4: 状态机骨架**

`Idle → Selecting → Manual → Finishing/Cancelled`。
本任务只做 Idle/Selecting/Manual/Cancelled 与 Enter→Finishing 的**骨架**，
Manual 里还不接抓帧（那是 Task 4）。

- [ ] **Step 5: 接线到 App**

新热键 → `ScrollCaptureController.Start()`。托盘菜单也加一项「长截图」（可后置）。

- [ ] **Step 6: 手工验证**

按 `Ctrl+Alt+L` → 出现红框 + 工具条 → 中间能正常点下面的窗口（穿透生效）→
`Esc` 全部关闭、无残留窗口。**此时不产生任何图**。

- [ ] **Step 7: Commit** `feat: scroll capture overlay and hotkey`

---

### Task 4: 手动模式接入真实抓帧

**Files:**
- Modify: `src/Sillshot/ScrollCapture/ScrollCaptureController.cs`

- [ ] **Step 1: Manual 状态起 DispatcherTimer（`TimerIntervalMs`）**

每 tick：抓横带 → 与上次比 → 变化够大才抓整帧 → `Stitcher.Append` → 更新工具条。
拼接成功才刷新「已拼 N px」（用户唯一的反馈）。

- [ ] **Step 2: 单屏校验**

选区必须完整落在一个显示器内；否则提示「长截图需要在单块屏幕内」并退出。

- [ ] **Step 3: Finishing 生成图 → Shot 入队**

```csharp
var bmp = stitcher.ToBitmap();   // 已 Freeze
AcceptCapture(bmp);              // 与普通截图同一条路
```

- [ ] **Step 4: 手工验证**

找一个长的网页/文档 → 手动滚动 → 工具条数字增长 → `Enter` → 长图挂到绳上 → 点击能复制。

- [ ] **Step 5: Commit** `feat: manual scroll capture stitching`

---

### Task 5: 编辑标注输出缩放到 70%

**Files:**
- Modify: `src/Sillshot/Editor/EditorOverlay.xaml.cs`（`Confirm()`）

- [ ] **Step 1: 在 Confirm 里缩放**

```csharp
const double OutputScale = 0.70;   // 用户要求：编辑后的图整体缩到 70%
...
var baked = AnnotationRenderer.Bake(_source, _annotations.Snapshot());
_result = ScaleDown(baked, OutputScale);
```

`ScaleDown` 用 `TransformedBitmap` + `ScaleTransform(0.7, 0.7)`，然后 `Freeze()`。

- [ ] **Step 2: 验证**

探针：构造 400×300 图，走编辑确认路径，断言输出为 280×210。

- [ ] **Step 3: Commit** `feat: scale edited screenshots to 70 percent`

---

### Task 6: ScrollInjector（SendInput + 光标接管）+ 弹窗提示

**Files:**
- Create: `src/Sillshot/ScrollCapture/ScrollInjector.cs`
- Modify: `src/Sillshot/Interop/NativeMethods.cs`（`SendInput`、`INPUT`、`SetCursorPos`、`ShowCursor`、`GetCursorPos` 已有）

**用户要求：注入前**只弹一个提示**，不做确认对话框。**

- [ ] **Step 1: 加 P/Invoke**

`INPUT`（x64 = 40 字节）、`MOUSEINPUT`、`SendInput`、`SetCursorPos`、`ShowCursor`。

- [ ] **Step 2: 实现 ScrollInjector**

```csharp
public static void SendWheel(int notches)   // 正数向上，负数向下
```
一次 `SendInput` 发多个 delta；`Marshal.SizeOf<INPUT>()`，不写死 28。

- [ ] **Step 3: 光标接管（try/finally 必须写对）**

记录原位置 → 移到选区中心 → `ShowCursor(false)` → 循环 → `finally` 里
`ShowCursor(true)` + `SetCursorPos(原位置)`。**这条写错会让光标永久消失。**

- [ ] **Step 4: 弹提示（非确认）**

进入自动模式时在工具条上显示一行提示即可（不弹模态框、不等用户点确认）。

- [ ] **Step 5: 手工验证**

写一个「按 A 滚一屏就停」的最小版本：断言画面确实滚动了，且光标已还原。

- [ ] **Step 6: Commit** `feat: wheel injection and cursor takeover`

---

### Task 7: AutoScrollDriver 完整循环

**Files:**
- Create: `src/Sillshot/ScrollCapture/AutoScrollDriver.cs`
- Modify: `src/Sillshot/ScrollCapture/ScrollCaptureController.cs`

- [ ] **Step 1: 收敛检测**

`deadline = now + ConvergeTimeoutMs`；每 `StableSampleMs` 抓一次横带；
`|delta| < StableEpsilonPx` 连续 `StableCountRequired` 次 → 认为滚完。

- [ ] **Step 2: 主循环 + 自适应步长**

按规格 §9.3 的伪代码：初始 `step = H*0.70`，按 `gap = H - dy` 调步长，
`clamp(H*0.25, H*0.85)`。

- [ ] **Step 3: 三种误判对策（规格 §9.4，必须全实现）**

| 误判 | 对策 |
|---|---|
| 加载慢 | 连续 2 次稳定 + 「到底」连续 2 轮 |
| 惯性滚动 | 只抓稳定后的整帧（`stableCount>=2`） |
| 到底回弹 | 方向相反且 `|dy|<4px` 时忽略 |

- [ ] **Step 4: 到底判定与降级**

`dy ≈ 0` 连续 `EndRoundsRequired` 轮 → Finishing。
画面完全无变化同样连续 2 轮 → 降级回 Manual（**保留已拼内容**）+ 工具条提示。

- [ ] **Step 5: Commit** `feat: auto scroll driver`

---

### Task 8: 落地链路核对 + 版本收尾

**Files:**
- Modify: `src/Sillshot/Sillshot.csproj`（`<Version>0.4.0</Version>`）
- Modify: `README.md`

- [ ] **Step 1: 逐条核对规格 §11 检查清单**

- `Shot.ApproxBytes` 对长图是否加速淘汰（记录，必要时给长图放宽预算）
- `PegView` 显示超长图不崩（缩成窄条）——必要时加「等比缩放 + 顶部对齐」分支
- 撤销栈能恢复长图
- 拖出/另存为 PNG 能处理大尺寸

- [ ] **Step 2: 版本 0.4.0 + README 补「长截图」与「编辑缩放到 70%」两节**

- [ ] **Step 3: 全量测试 + `--selftest` + 打包两个 zip + tag `v0.4.0`

- [ ] **Step 4: Commit** `chore: release v0.4.0`

---

## 自检记录

- **Spec 覆盖**：FrameGrabber(§6)→T1；BandProbe(§7)+Stitcher(§8)→T2；Overlay(§5)+热键(§4)→T3；
  手动模式(§10)→T4；编辑缩放→T5；ScrollInjector(§9.1/9.2)→T6；AutoScrollDriver(§9.3/9.4/9.5)→T7；
  落地核对(§11)+参数表(§12)→T2(选项)/T8；测试要求(§13)→T2 与各任务手工验证。
- **明确不做**（规格 §15）：横向滚动、DXGI、OpenCV、实时预览、分段保存。
- **占位符**：无 TBD；关键算法给了伪代码与判定条件。
- **类型一致**：`Stitcher.Append` 返回 `StitchResult`，T2 定义、T3/T4/T7 消费；`ScrollCaptureOptions` T2 定义、T2/T6/T7 消费。

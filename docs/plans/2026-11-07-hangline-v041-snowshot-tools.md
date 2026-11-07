# Hangline v0.4.1 实现计划：Snow Shot 编辑工具移植 + 窗口嗅探

> **For agentic workers:** REQUIRED SUB-SKILL: use superpowers:subagent-driven-development.
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把截图编辑器从 5 个工具扩展到 **23 个**（对齐 Snow Shot），并加入基于
UI Automation 的**窗口/控件自动嗅探**；版本 0.4.1。

**Architecture:** 现有编辑器已是「标注指令对象 + UndoStack + 烘焙」结构，扩展只需
**新增 Annotation 子类 + 一个工具枚举项 + 渲染分派**，不重构内核。窗口嗅探独立成
`WindowSniffer`（UIA 托管封装），由 `CaptureOverlay` 消费。

**Tech Stack:** .NET 10 / WPF / C#。**零第三方依赖**：UIA 用系统自带的
`UIAutomationClient.dll`（已实测可引用）。

**参考:** `docs/snowshot-reference.md`（实测笔记，含验证过的 API 用法）

## Global Constraints

- 现有 23 个既有测试文件不得退化；当前基线见各任务「跑测试」步骤。
- `Hangline.Core` 里的几何/滤镜算法必须是**纯逻辑**（可单测、无 WPF）。
- `Hangline` 里的 Annotation 类才用 WPF 类型。
- 所有 P/Invoke 进 `NativeMethods.cs`。
- `CaptureOverlay` 的既有拖框/单击/Enter/Esc 行为**不得回退**。
- 中文 UI 文案与注释。
- **禁止改 `Hangline.csproj` 的 BOM**（首字节必须 239）。用 `edit` 工具，不要用
  PowerShell 整体重写。实测教训：edit 会吃掉 BOM，需要字节级恢复。

---

## 阶段一：窗口/控件嗅探（独立，先做）

### Task 1: WindowSniffer（UIA 封装）

**Files:**
- Modify: `src/Hangline/Hangline.csproj`（加两个 Reference）
- Create: `src/Hangline/Capture/WindowSniffer.cs`
- Modify: `src/Hangline.Core/WindowPickPolicy.cs`（扩充策略）
- Test: `tests/Hangline.Core.Tests/WindowPickPolicyTests.cs`（补充）

**Interfaces — Produces:**
```csharp
public readonly record struct SniffedRegion(
    int X, int Y, int Width, int Height,   // 物理像素，屏幕绝对坐标
    int ProcessId,
    string ControlTypeName,
    string Label);

public static class WindowSniffer
{
    /// <summary>光标处的控件区域；取不到返回 null。必须 try/catch 内部异常。</summary>
    public static SniffedRegion? Probe(int cursorX, int cursorY, int selfProcessId);
}
```

- [ ] **Step 1: csproj 加 UIA 引用**

在 `src/Hangline/Hangline.csproj` 的 `<ItemGroup>` 里加（**用 edit，不要重写文件**）：
```xml
    <Reference Include="UIAutomationClient">
      <HintPath>C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationClient.dll</HintPath>
    </Reference>
    <Reference Include="UIAutomationTypes">
      <HintPath>C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationTypes.dll</HintPath>
    </Reference>
```
改完立即检查首字节仍是 239。

- [ ] **Step 2: 扩充 WindowPickPolicy 的纯逻辑 + 失败测试**

`WindowPickPolicy` 加：
```csharp
/// <summary>控件类型是否值得当作"要截的区域"。</summary>
public static bool IsAdoptableControlType(string controlTypeName);
```
规则：接受 `Window|Pane|Document|Group|Custom`；拒绝 `ScrollBar|TitleBar|MenuItem|Separator`
（这些太窄或是装饰）。测试覆盖每个分支。

- [ ] **Step 3: 跑测试确认失败**

- [ ] **Step 4: 实现 WindowPickPolicy 新方法**

- [ ] **Step 5: 实现 WindowSniffer**

要点（全部来自实测）：
```csharp
using System.Windows.Automation;

public static SniffedRegion? Probe(int x, int y, int selfPid)
{
    try
    {
        var elem = AutomationElement.FromPoint(new System.Windows.Point(x, y));
        if (elem is null) return null;

        var cur = elem.Current;          // 读属性可能抛异常，整体包在 try 里
        if (cur.ProcessId == selfPid) return null;
        if (!WindowPickPolicy.IsAdoptableControlType(cur.ControlType.ProgrammaticName)) return null;

        var r = cur.BoundingRectangle;
        if (r.Width < 24 || r.Height < 24) return null;

        return new SniffedRegion(
            (int)r.X, (int)r.Y, (int)r.Width, (int)r.Height,
            cur.ProcessId,
            cur.ControlType.ProgrammaticName,
            cur.Name ?? "");
    }
    catch (Exception) { return null; }   // 实测：有的元素读属性必抛
}
```
**注意**：`FromPoint` 的 x/y 必须是**物理像素**，且进程需 PerMonitorV2。项目已有
`app.manifest` 声明 DPI，确认它是 PerMonitorV2；若不确定，在 `Probe` 内部不做换算，
由调用方传物理像素。

- [ ] **Step 6: 跑测试确认通过 + 写探针实测**

探针（`%TEMP%`，不进仓库）：把光标移到记事本上，断言拿到 `Document` 类型的区域，
尺寸合理（不是整屏 1920x1080）。

- [ ] **Step 7: Commit** `feat: sniff the window or control under the cursor via UIA`

---

### Task 2: CaptureOverlay 接入悬停预览

**Files:**
- Modify: `src/Hangline/Capture/CaptureOverlay.xaml(.cs)`

**Interfaces — Consumes:** Task 1 的 `WindowSniffer.Probe`。

- [ ] **Step 1: 悬停时探测并画高亮框**

`OnMouseMove` 里节流 50ms 调 `Probe`；命中则画半透明高亮矩形 + 尺寸标签
（复用现有 `SizeTag` 样式）。**不要**在拖动中探测。

- [ ] **Step 2: 单击采纳**

`OnMouseLeftButtonUp` 里区分「单击（位移<4px）」与「拖框」：
单击且当前有 sniffedRegion → 直接用它作为选区并 Commit。保留既有全部行为。

- [ ] **Step 3: 探针验证**

构造覆盖层，直接调用内部方法设置 region，断言高亮元素可见、尺寸正确。
**不合成鼠标事件。**

- [ ] **Step 4: Commit** `feat: hover preview and click-to-adopt in the capture overlay`

---

## 阶段二：编辑工具扩展

> 每个任务统一模式：
> 1. `Hangline.Core` 加纯几何/滤镜算法（若需要）
> 2. `Editor` 加 `Annotation` 子类
> 3. `EditorTool` 枚举加项
> 4. 工具条加按钮
> 5. 烘焙走 `AnnotationRenderer`

### Task 3: 序号标注（SerialNumber）

**Files:** Create `src/Hangline.Core/SerialNumberFormat.cs`、`src/Hangline/Editor/SerialNumberAnnotation.cs`

**Interfaces — Produces:** `SerialNumberFormat.ToText(long n, NumericType t) → string`
（Arabic / Roman / LowercaseLetters / UppercaseLetters / Chinese）
`SerialNumberAnnotation(int number, int x, int y, SerialNumberType shape, Color color)`

- [ ] **Step 1: 写失败测试**

`SerialNumberFormat.ToText`：1→"1"/"I"/"a"/"A"/"一"，4→"IV"，27→"AA"，覆盖边界。
罗马数字要处理 4/9/40/90（减法记法），中文 1→一、10→十、11→十一、20→二十。

- [ ] **Step 2: 跑测试确认失败**
- [ ] **Step 3: 实现 SerialNumberFormat**
- [ ] **Step 4: 跑测试确认通过**
- [ ] **Step 5: 实现 SerialNumberAnnotation**

画法：圆形/方形徽章（实心 or 描边）+ 居中文字。序号自动递增（编辑器维护计数器）。

- [ ] **Step 6: 接入工具条 + 枚举**
- [ ] **Step 7: Commit** `feat: serial number annotation`

---

### Task 4: 矩形/椭圆/菱形/气泡形状（Shape）

**Files:** Create `src/Hangline.Core/ShapeGeometry.cs`、`src/Hangline/Editor/ShapeAnnotation.cs`

**Interfaces — Produces:**
`ShapeGeometry.Diamond(rect) → Vec2[4]`
`ShapeGeometry.ThoughtBubble(rect) → (ellipse rect, IEnumerable<Vec2> tail)`
`ShapeAnnotation(Rect rect, ShapeKind kind, Color stroke, Color fill, double strokeWidth, double cornerRadius)`

- [ ] **Step 1: 写失败测试** —— 菱形四顶点、气泡尾巴点序列、椭圆外接矩形
- [ ] **Step 2-4: TDD 循环**
- [ ] **Step 5: 实现 ShapeAnnotation**（Rectangle/Ellipse/Diamond/ThoughtBubble）
- [ ] **Step 6: 接入**
- [ ] **Step 7: Commit** `feat: rectangle, ellipse, diamond and bubble shapes`

---

### Task 5: 高亮工具（矩形高亮 / 画笔高亮 / 聚光灯）

**Files:** Create `HighlightAnnotation.cs`；`Hangline.Core` 加 `SpotlightGeometry.cs`

**语义**：高亮 = 在选区**之外**压暗、保留选区明亮（区别于普通半透明填充）。
聚光灯 = 同上但形状可选矩/椭圆，且暗度可调。

- [ ] **Step 1: 写失败测试** —— `SpotlightGeometry.Mask(bounds, hole, shape)` 产出的
  环形区域（外框减去洞）顶点/段数正确
- [ ] **Step 2-4: TDD**
- [ ] **Step 5: 实现三种 Annotation**
- [ ] **Step 6: 接入**
- [ ] **Step 7: Commit** `feat: highlight and spotlight annotations`

---

### Task 6: 画笔擦除 / 矩形擦除

**语义**：擦除不是"画白"，而是让该区域**露出原图**（撤销涂鸦）。实现方式：
擦除是一种标注，烘焙时它**跳过**（即它的区域内的其它标注不被绘制）。

**Files:** Create `EraserAnnotation.cs`、`Hangline.Core/EraseMask.cs`

- [ ] **Step 1: 写失败测试** —— `EraseMask.Apply(annotations, erasers)` 返回应绘制的
  标注子集：擦除区内的标注被剔除
- [ ] **Step 2-4: TDD**
- [ ] **Step 5: 实现 + 接入**
- [ ] **Step 6: Commit** `feat: rectangular and brush erasers`

---

### Task 7: 滤镜族（马赛克/高斯模糊/灰度/反相/亮度/浮雕）

**Files:** Modify `src/Hangline/Editor/AnnotationRenderer.cs`；Create
`src/Hangline.Core/ImageFilters.cs`

**Interfaces — Produces:**
```csharp
public enum FilterKind { Mosaic, GaussianBlur, Grayscale, Invert, Brightness, Emboss }
public static class ImageFilters
{
    // 全部对 BGRA 缓冲区原地操作，纯函数式、可单测
    public static void Apply(byte[] bgra, int w, int h, Rect2 area, FilterKind kind, double strength);
}
```

- [ ] **Step 1: 写失败测试**

每种滤镜一个断言：灰度后 R==G==B；反相后 255-v；亮度 strength=0 不变、1 变白；
马赛克块内一致；模糊后相邻像素差变小；强度 0 → 全部像素不变（**这是关键**：
strength=0 必须是无操作，否则"轻轻一点就糊了"）。

- [ ] **Step 2-4: TDD**
- [ ] **Step 5: 接入过滤工具（矩形滤镜 + 画笔滤镜）**
- [ ] **Step 6: Commit** `feat: filter family for rectangle and brush`

---

### Task 8: 文字增强 + 对话气泡 + 括号

**Files:** Modify `TextAnnotation.cs`；Create `SpeechBubbleAnnotation.cs`、`BracketAnnotation.cs`

- [ ] **Step 1-4: TDD**（气泡尾巴几何、括号长度计算）
- [ ] **Step 5: 实现**
- [ ] **Step 6: Commit** `feat: speech bubble and bracket annotations`

---

### Task 9: 测距 / 测角

**Files:** Create `src/Hangline.Core/Measurement.cs`、`DistanceAnnotation.cs`、`AngleAnnotation.cs`

**Interfaces — Produces:**
`Measurement.DistanceLabel(double px, DistanceUnit unit, double factor, int decimals) → string`
`Measurement.AngleDegrees(Vec2 vertex, Vec2 a, Vec2 b) → double`

- [ ] **Step 1: 写失败测试** —— 单位换算（1cm=96/2.54 px）、角度计算（直角=90、
  钝角>90）、小数位截断
- [ ] **Step 2-4: TDD**
- [ ] **Step 5: 实现 + 接入**
- [ ] **Step 6: Commit** `feat: distance and angle measurement`

---

### Task 10: 放大镜 / 水印

**Files:** Create `MagnifierAnnotation.cs`、`WatermarkAnnotation.cs`

- 放大镜：从原图取源区域，按 `factor` 放大画到目标矩形（烘焙时也要真做）。
- 水印：平铺文字，带角度/间距/透明度。

- [ ] **Step 1-4: TDD**（平铺网格计算、放大采样坐标映射）
- [ ] **Step 5: 实现 + 接入**
- [ ] **Step 6: Commit** `feat: magnifier and watermark`

---

### Task 11: 箭头头型与线型

**Files:** Modify `Annotations.cs`（ArrowAnnotation）、`Hangline.Core/ArrowGeometry.cs`

支持 14 种箭头头（None/Arrow/Bar/Dot/Circle/CircleOutline/Triangle/TriangleOutline/
Diamond/DiamondOutline/Crowfoot*/IndentedTriangle）+ 3 种线型（Solid/Dashed/Dotted）。
**可以先做常用的 6 种**（Arrow/Triangle/Bar/Dot/Circle/Diamond），其余留接口。

- [ ] **Step 1-4: TDD**（每种头型的顶点计算）
- [ ] **Step 5: 实现**
- [ ] **Step 6: Commit** `feat: arrowhead and stroke styles`

---

## 阶段三：收尾

### Task 12: 版本 0.4.1 + README + 打包

- [ ] 版本升 `0.4.1`（csproj，**保住 BOM**）
- [ ] README 补工具清单与窗口嗅探小节
- [ ] 全量测试 + `--selftest` + 两个 zip + tag `v0.4.1`

---

## 自检记录

- **参考实现覆盖（v0.4.1 交付后校正）**：`docs/snowshot-reference.md` 的参考表实为
  **22 项**（原文标题误写「23」，表只有 22 行）。本轮**独立落地 20 项**（`Shape` 拆成
  矩形/椭圆/菱形/思考气泡 4 个按钮，`Eraser` 拆成矩形/画笔擦除 2 个），
  加上 `Line`（以 `ArrowheadKind.None`「无头」状态提供，数学上等价直线）。
  **未落地 1 项**：`Select`（选中/移动已有标注）—— 它需要给全部标注类加可变副本 +
  给 `UndoStack` 加 `Replace` 语义 + 命中测试 + 拖拽手柄，与本计划「不重构内核」的
  架构约束冲突，归 v0.4.2。**故原「Task 3-11 覆盖全部」的断言是错的，已修正**。
  窗口嗅探（Task 1-2）已交付。
- **不做的**：手绘笔触（Architect/Artist/Cartoonist）、AutoFilter 的智能识别（依赖
  原生视觉模型）、SmartErase / RestoreBackground（同上）。这些在计划里明确排除，
  不写成 TBD。
- **风险**：Task 6 的擦除语义（剔除其它标注）会与 UndoStack 交互，需在实现时确认
  撤销仍然是「移除最后一个指令」，不特殊处理。

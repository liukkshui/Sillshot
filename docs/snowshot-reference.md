# Snow Shot 参考实现笔记（v0.4.0 移植用）

> 本文是**实测验证过的事实**，不是猜测。所有"已验证"标记都附了实跑输出。

## 1. 窗口/控件自动嗅探（已验证可行）

### 1.1 Snow Shot 的做法

源码 `snow-crates/crates/snow-ui-selector/src/windows/mod.rs`：

- 用 **UI Automation (UIA)** 的 `ElementFromPoint` 拿**最深层控件**，MSAA 作为兜底后端。
- **必须最早开启 PerMonitorV2**：`SetProcessDpiAwarenessContext(PER_MONITOR_AWARE_V2)`，
  否则光标坐标（物理像素）与 UIA 返回的边界坐标不一致，高缩放下会整体偏移。
- COM apartment-bound，必须同线程创建与使用；排除自身 hwnd。
- `query` 带**渐进式 progress 回调**，可以在探测过程中就画高亮预览。

### 1.2 本项目的验证结果（已实跑）

手写 COM 接口（`IUIAutomation` vtable 顺序）**不可靠**：
- `get_CurrentBoundingRectangle` 返回 `E_POINTER`，随后 `0xC0000005` 崩溃。
- 结论：**不要手写 COM vtable**。

**改用托管程序集，完全可用**：
```xml
<Reference Include="UIAutomationClient">
  <HintPath>C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationClient.dll</HintPath>
</Reference>
<Reference Include="UIAutomationTypes">
  <HintPath>C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF\UIAutomationTypes.dll</HintPath>
</Reference>
```
`.NET 10` 项目可直接引用并编译通过、运行正常。

实跑输出（光标停在记事本上）：
```
(750,312) -> [文本编辑器] ControlType.Document pid=32220 rect=-1,82 1922x899
```
即精确命中了**文本编辑控件**，而不是整个窗口 `Window` 类型。

`AutomationElement.RootElement.FindAll(TreeScope.Children, ...)` 也能正常枚举桌面顶层窗口。

### 1.3 移植要点

- `AutomationElement.FromPoint(new System.Windows.Point(x, y))` —— x/y 用**物理像素**，
  且进程必须是 PerMonitorV2，否则要自己换算。
- 拿 `e.Current.BoundingRectangle`（`Rect`，物理像素）→ 换算成选区。
- `e.Current.ProcessId` 用于排除自身进程。
- `e.Current.ControlType` 用于过滤（比如只接受 `Document` / `Pane` / `Window` 等）。
- **必须 try/catch 包住**：有的元素读属性会抛异常（已验证会抛）。

---

## 2. 绘图工具清单（23 个）

源码 `snow_draw_engine_qt/include/snow_draw_engine_qt/snow_canvas_types.h`，`SnowCanvasTool` 枚举：

| # | 工具 | 说明 |
|---|---|---|
| 1 | `Select` | 选中/移动对象 |
| 2 | `Shape` | 矩形/椭圆/菱形/气泡（`SnowCanvasRectangleShape`） |
| 3 | `Arrow` | 箭头（直线/曲线/折线，两种头型族，14 种箭头头） |
| 4 | `Line` | 直线 |
| 5 | `FreeDraw` | 自由画笔 |
| 6 | `RectangleHighlight` | 矩形高亮 |
| 7 | `Eraser` | 橡皮 |
| 8 | `RectangleFilter` | 矩形滤镜（马赛克等） |
| 9 | `Watermark` | 水印（可平铺，带模板） |
| 10 | `Text` | 文字 |
| 11 | `SerialNumber` | 序号（圆形/方形，实心/描边，阿拉伯/罗马/字母/中文） |
| 12 | `PenHighlight` | 画笔高亮 |
| 13 | `PenFilter` | 画笔滤镜（涂抹式） |
| 14 | `Spotlight` | 聚光灯 |
| 15 | `AutoFilter` | 自动识别敏感区域滤镜 |
| 16 | `RectangleEraser` | 矩形擦除 |
| 17 | `BrushEraser` | 画笔擦除（`strokeWidth` 默认 30） |
| 18 | `Distance` | 测距（8 种单位 px/cm/m/km/mm/pt/in/ft） |
| 19 | `Angle` | 测角（度/弧度，可定小数位） |
| 20 | `Magnifier` | 放大镜（factor 默认 2.0，可带引线） |
| 21 | `SpeechBubble` | 对话气泡 |
| 22 | `Bracket` | 括号标注 |

### 2.1 滤镜类型（`SnowCanvasFilterType`）

`Mosaic`(0) / `GaussianBlur` / `Grayscale` / `Inversion` / `Emboss`(4) /
`SmartErase`(5) / `Brightness`(6) / `RestoreBackground`(7)

统一参数：`strength`（0.5 默认）、`opacity`（1.0）、`strokeWidth`（2.0）。

### 2.2 样式模型

`SnowCanvasShapeStyle` 关键字段：
`fill` / `fillStyle`(Solid|Border|Line|CrossLine) / `stroke` / `strokeWidth` /
`cornerRadii`(四角独立) / `startArrowhead` / `endArrowhead` / `strokeStyle`(Solid|Dashed|Dotted) /
`arrowType`(Straight|Curve|Elbow) / `arrowShaftType`(Plain|Tapered) / `arrowRatio` /
`opacity` / `highlightShape`(Rectangle|Ellipse) / `shape`(Rectangle|Ellipse|Diamond|ThoughtBubble)

`SnowCanvasArrowhead` 共 14 种：`None|Arrow|Bar|Dot|Circle|CircleOutline|Triangle|
TriangleOutline|Diamond|DiamondOutline|CrowfootOne|CrowfootMany|CrowfootOneOrMany|IndentedTriangle`

### 2.3 本次移植的范围决策

用户确认：**23 个工具全做，实用级样式**（不做 Architect/Artist/Cartoonist 手绘笔触）。

---

## 3. 长截图运动估计（与编辑工具无关，另见独立笔记）

`snow-stitch-images/src/estimator.rs` 用 **ORB 特征点 + 双向互匹配**，与当前项目用的
行哈希 + LCS 是两条不同路线。本次移植**只取编辑工具与窗口嗅探**，长截图算法维持现状。

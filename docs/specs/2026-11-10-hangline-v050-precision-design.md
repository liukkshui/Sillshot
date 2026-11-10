# Hangline v0.5.0 设计：Snow Shot 标注系统精准复刻

> 目标：把标注系统从「工具名对齐」提升到「行为与参数对齐」Snow Shot。
> 基线：`v0.4.1`（22 个工具骨架正确，缺精度）
> 分支：`feat/v0.5.0-precision`

## 一、问题陈述

0.4.1 按 `docs/plans/2026-11-07-hangline-v041-snowshot-tools.md` 移植了 Snow Shot 的工具栏，
但核对源码后发现**复刻停在「按钮有、行为差」的层面**。逐项实测差距如下（证据均来自
`snow_draw_engine_qt/include/snow_draw_engine_qt/snow_canvas_types.h` 与本地源码 grep）：

| 维度 | Snow Shot | 0.4.1 现状 | 缺口 |
|---|---|---|---|
| 距离单位 | 9 种（含 `Um`） | 8 种 | 少 `Um` |
| 箭头头 | 14 种 | 8 实现 + 8 占位（退化成 Arrow） | 占位一半 |
| 箭头形态 | Straight/Curve/Elbow | 仅直线 | 缺 2 |
| 箭杆 | Plain/Tapered | 仅 Plain | 缺 1 |
| 画笔渲染 | Architect/Artist/Cartoonist | 无 | 整块缺 |
| 圆角 | 四角独立 `CornerRadii` | 单一值 | 退化 |
| 填充 | Solid/Border/Line/CrossLine | 仅描边 | 缺 3 |
| 选中系统 | Select + 8 对齐 + 4 层级 | 无 | 整块缺 |
| 吸附/网格 | 8px 吸附 + 20px 网格 | 无 | 整块缺 |
| 测角 | Directed/Interior | 仅 Interior | 缺 1 |

## 二、架构决策

### 2.1 Select 的架构选择：不可变换对象（方案 A）

现状 `UndoStack<T>` 是纯追加模型（`Push`/`Undo`/`Redo`），`Annotation` 全部字段只读。
`Select` 需要「修改已画上去的标注」，与当前架构冲突——这正是 0.4.1 把它推迟到 v0.4.2
的根本原因。

**采用方案 A：不可变换对象 + 单次替换。**

```csharp
public abstract class Annotation
{
    // 返回平移后的新实例，原实例不变
    public abstract Annotation Translate(double dx, double dy);
}

// UndoStack 新增（不改变现有语义）
public void Replace(int index, T item);
```

拖动交互：
1. 拖动过程中**只更新预览层**（`Canvas` 临时元素），不动 `UndoStack`；
2. 松手时提交一次 `Replace(index, 原标注.Translate(dx,dy))`；
3. 一次拖动 = 一步撤销。

**理由**：
- 保住「撤销 = 移走最后一个」的简单语义，现有 497 个测试的假设全部成立；
- 拖动不会被拆成几百步进栈；
- `Snapshot()` 返回的引用不会被中途修改（可变方案下渲染可能读到半改状态）。

代价：22 个 Annotation 类各写一个 `Translate`（每处 5~10 行）。

### 2.2 分层约束（沿用现有约定）

| 层 | 职责 | 禁止 |
|---|---|---|
| `Hangline.Core` | 纯几何/算法/样式数据结构 | 引用 `System.Windows` |
| `Hangline` | `Annotation` 子类、渲染、WPF 类型 | 承载可单测的算法 |
| `NativeMethods.cs` | 全部 P/Invoke | — |

## 三、分阶段实现

### 阶段一：样式系统补全（零架构风险）

纯加法：新增数据结构 + 补实现，**不触碰 `UndoStack`**。

| # | 内容 | 新建/修改 | 验收断言 |
|---|---|---|---|
| 1 | `CornerRadii(TL,TR,BR,BL)` | 新建 `Core/CornerRadii.cs` | 四角独立生效；全 0 = 直角 |
| 2 | `FillStyle`: Solid/Border/Line/CrossLine | 新建 `Core/FillStyle.cs` | Line/CrossLine 的线距按源码 `gap` 计算 |
| 3 | 箭头头补 6 个实现 | 改 `Core/ArrowheadGeometry.cs` | `CircleOutline`/`DiamondOutline`/`IndentedTriangle`/`Crowfoot*` 顶点正确 |
| 4 | `ArrowType`: Straight/Curve/Elbow | 新建 `Core/ArrowPath.cs` | Curve 用二次贝塞尔；Elbow 在 80% 处折 |
| 5 | `ArrowShaftType`: Plain/Tapered | 同上 | Tapered 末端宽度收缩到 `arrowRatio` |
| 6 | `StrokeRenderingStyle` 三笔触 | 新建 `Core/BrushStroke.cs` | Architect 直线化、Artist 平滑、Cartoonist 加粗抖动幅度固定 |
| 7 | `DistanceUnit.Um` | 改 `Core/Measurement.cs` | 1px = 1/96 in = 264.583 µm |
| 8 | `AngleType.Directed` | 同上 | 有向角 0~360，内角 0~180 |
| 9 | 默认值对齐源码 | 改各 Annotation | 水印 30°/56/0.16；聚光灯 0.64；序号 24/2.0；文字 30/#F4212C |

**阶段一不改变任何现有工具的外部行为**，除默认值微调外。

### 阶段二：Select 选中系统

| 内容 | 说明 |
|---|---|
| `Annotation.Translate(dx,dy)` | 22 个类各实现一个 |
| `UndoStack.Replace(index,item)` | 保留原 `Push` 语义 |
| 命中测试 `Annotation.HitTest(point)` | 按 `Bounds` + 形状精确判定 |
| 选中框 + 8 缩放手柄 | 预览层绘制，不进撤销栈 |
| 多选（框选、Shift 加选） | 选中集合维护在编辑器 |
| 层级 4 种 | SendToBack/SendBackward/BringForward/BringToFront |
| 对齐 6 种 + 分布 2 种 | 至少 2 个选中项时可用 |
| Delete 删除选中 | 走 `UndoStack` |

### 阶段三：吸附与网格

严格对齐源码 `SnowCanvasSnapConfig` / `SnowCanvasGridConfig`：

| 参数 | 值 |
|---|---|
| `distance` | 8.0 |
| `lineColor` | `#FF6B6B` |
| `lineWidth` | 1.0 |
| `markerSize` | 8.0 |
| `gapDashLength` / `gapDashGap` | 4.0 / 4.0 |
| `grid.size` | 20.0 |
| `enablePointSnaps` / `enableGapSnaps` / `showGuides` | 三个开关 |

吸附目标：其它标注的边缘与中心线、画布中心、网格线。

## 四、明确不做

| 不做 | 理由 |
|---|---|
| `SmartErase` / `RestoreBackground` 滤镜 | 依赖外部视觉模型，Snow Shot 本身也是调服务 |
| `AutoFilter` 自动敏感区域 | 同上 |
| 录屏 / 贴图浮窗 / 翻译 / 二维码 / MCP | 属新功能域，非本阶段范围 |
| 换语言重写 | 用户已确认继续 C#/WPF（13,717 行源码 + 4,838 行测试是资产） |

## 五、验收标准

**自动验收（我能做）**
- `dotnet build -c Release` 零警告零错误
- 497 个既有测试**一个不少全部通过**
- 每个新增特性至少一条单测
- 进程可启动、无未处理异常

**人工验收（需要你看）**
- 拖动标注手感、吸附是否跟手
- 三笔触视觉差异是否明显
- 圆角/填充样式看着是否正确

## 六、风险

| 风险 | 缓解 |
|---|---|
| `Translate` 遗漏某个类 | 阶段二加一条反射测试：所有 `Annotation` 子类必须重写 `Translate` |
| 默认值改动影响既有测试 | 阶段一逐项跑测试确认，不通过则回退该项 |
| 吸附干扰既有拖动行为 | 吸附默认关闭（对齐源码 `enabled = false`） |
| csproj BOM 被破坏 | 只用 `edit`，改完检查首字节 239 |

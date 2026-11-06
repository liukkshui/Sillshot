# Hangline v3.0 设计文档

- 日期：2026-11-07
- 基线：v0.2.1（`cae8b6e`，region 已移除）
- 定位：v3.0 是一次功能大版本，新增 5 个用户可见功能 + 1 处视觉调优，全部落在设置界面里可控。

---

## 1. 目标与范围

| # | 功能 | 一句话 |
|---|---|---|
| 1 | 开机自启动 | 写注册表 Run 项，设置里可开关 |
| 2 | 热键自动嗅探 | 点按钮后抓取用户按下的组合键，填进输入框并当场验证可注册 |
| 3 | 便笺缩小 | 便笺从 200×162 缩到 160×120 |
| 4 | 自动弹出开关 | 截图、文本**各自一个**开关，默认都开 |
| 5 | 便笺文字样式 | 字体、字号、加粗、倾斜可配 |
| 6 | 滚动过渡距离优化 | 滚轮过渡从 46 DIP 收到 44 DIP（轻快），入场偏移同步缩短 |
| 7 | 图片高度上限 | 默认条子高度的 40%，设置里 10% 一档可调；为长截图做准备 |

### 非目标（v3.0 不做）

- 长截图功能本身（本次只做「高度上限」这一前置约束）
- 开机自启的「启动后自动隐藏到托盘」等附带行为
- 热键嗅探的冲突自动推荐（只做"抓取 + 验证 + 提示"，不自动换键）

---

## 2. 开机自启动

### 2.1 实现

写当前用户的注册表项，**不需要管理员权限**：

```
HKCU\Software\Microsoft\Windows\CurrentVersion\Run
  值名：Hangline
  值数据："<exe 完整路径>" --minimized
```

- 路径用 `Environment.ProcessPath` 取（不是 `Assembly.Location`，后者在单文件发布下可能为空）。
- 值名固定 `Hangline`，重复设置时覆盖，关闭时删除该值。
- 用 `RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64)` 保证 64 位视图。

### 2.2 设置项

- `AppSettings.LaunchAtLogin`（已存在字段，本次真正接线）。
- 设置窗加一个 CheckBox「开机自动启动」。
- 保存时立刻写/删注册表，失败则弹提示并把 CheckBox 复位。

### 2.3 启动参数

自启时传 `--minimized`：程序正常启动、托盘出现，但**条子不自动展开**（避免开机就弹一条东西在屏幕顶上）。

---

## 3. 热键自动嗅探

### 3.1 交互

设置窗里两个热键输入框各配一个按钮「嗅探」：

1. 点击按钮 → 弹出一个**无边框的小浮窗**（居中、置顶、半透明深色底），提示「请按下想使用的组合键」。
2. 浮窗持有键盘焦点，用 `PreviewKeyDown` 接收按键。
3. 只认**组合键**：必须至少含 Ctrl/Alt/Shift/Win 之一 + 一个主键（字母/数字/F1~F24）。单独按字母不认（会提示）。
4. 按下 `Esc` 取消嗅探。
5. 抓到有效组合 → 关闭浮窗 → 把 `Ctrl+Alt+S` 这种文本填回输入框 → **当场调用 `HotkeyService` 试注册**（先 `UnregisterAll`，试注册成功再恢复原热键；失败弹出「该组合已被占用」并清空输入框）。

### 3.2 为什么用浮窗而不是监听全局

全局键盘钩子（`WH_KEYBOARD_LL`）能抓到任意按键，但需要处理权限、输入法、键盘布局一堆边界，而且会**拦截所有程序**的按键（用户正在别的窗口打字也会被抓）。用一个**抢焦点的小浮窗**代价小得多、也安全。

### 3.3 关键实现点

- 浮窗必须能拿到键盘焦点——不能用 `WS_EX_NOACTIVATE`（那是条子的做法）。它是普通对话框，`ShowDialog` 即可。
- 判定主键：`Key` 枚举里排除修饰键（`LeftCtrl/RightCtrl/LeftAlt/…/LWin/RWin/Shift`）和 `Key.None`。
- 格式化：复用现有的 `HotkeyGesture.Format(mods, vk)`。
- 试注册：`HotkeyService.Register(testId, mods, vk)` 用一个临时 id（如 `99`），成功则立刻 `UnregisterHotKey(testId)` 释放。

---

## 4. 便笺缩小

### 4.1 改动

| 项 | 现值 | 新值 |
|---|---|---|
| 便笺宽 | 200 | **160** |
| 便笺高 | 162 | **120** |
| PegView 宽 | 200 | 160 |
| PegView 高 | 204 | 162 |
| 正文字号 | 12 | 11 |
| 内边距 | 6,4,6,6 | 5,3,5,5 |
| 最大显示行数 | MaxHeight 140 | 96 |

- **图片相框不动**（200×162），只有文本便笺缩小。
- 便笺的 `FrameBounds` 要跟着改，否则拖拽命中区会错位。

---

## 5. 自动弹出（截图与文本各一个开关）

### 5.1 行为

| 来源 | 触发点 | 行为 |
|---|---|---|
| 截图完成 | `App.StartCapture` 里 `store.Add` 成功后 | 若 `AutoShowOnScreenshot` 为真，则 `PrimaryLine.SlideIn()` |
| 复制文本 | `ClipboardWatcher` 里 `store.AddText` 成功后 | 若 `AutoShowOnCopy` 为真，则 `PrimaryLine.SlideIn()` |

两者**互相独立**，各自一个开关，互不影响对方。

### 5.2 设置项

- `AppSettings.AutoShowOnScreenshot`（bool，默认 `true`）
- `AppSettings.AutoShowOnCopy`（bool，默认 `true`）
- 设置窗两个 CheckBox：
  - 「截图后自动弹出晾衣绳」
  - 「复制文本后自动弹出晾衣绳」
- 关闭后：条目仍照常上绳，只是条子不自动滑出（用户手动呼出才看得到）。

> 为什么拆两个：截图通常是主动操作、希望立刻看到结果；而复制文本可能一天几十次（写代码、复制链接），每次都弹一条会烦。分开控制才合理。

### 5.3 实现注意

`App.StartCapture` 里当前是无条件 `_screens?.PrimaryLine?.SlideIn()`，要改成读设置判断。`ClipboardWatcher` 需要拿到一个"上绳后是否弹出"的回调或设置值（它目前只有 `ShotStore` 引用），最小改法：给 `ClipboardWatcher` 构造参数加一个 `Func<bool> shouldPopOut`，由 `App` 传入。

---

## 5A. 便笺文字样式设置

### 5A.1 可配置项

| 设置 | 类型 | 默认 | 范围 |
|---|---|---|---|
| 字体 | ComboBox（系统已装字体） | `Microsoft YaHei UI` | 本机字体列表 |
| 字号 | Slider | `11` | 9~16，整数 |
| 加粗 | CheckBox | `false` | — |
| 倾斜 | CheckBox | `false` | — |

### 5A.2 行为

- 只影响**文本便笺**的正文渲染，不影响图片相框、尺寸标签、菜单。
- 字号调大后便笺仍是 160×120 固定外框，文字超出时按现有 `TextTrimming` 显示省略号（不撑破卡片）。
- 已挂的便笺不会实时更新样式——保存设置后重建条子才生效（与高度上限一致的处理方式）。

### 5A.3 字体列表怎么取

`System.Windows.Media.Fonts.SystemFontFamilies` 枚举本机字体，按 `Source` 排序。默认项若不在列表里（极少数精简系统），回退到 `Microsoft YaHei UI` → `Segoe UI` → 第一个可用字体。

> 字体名可能带本地化后缀（如 "Microsoft YaHei" vs "Microsoft YaHei UI"），存用户选中的 `Source` 字符串即可，加载时用 `new FontFamily(name)` 容错回退。

---

## 6. 滚动过渡距离

| 参数 | 现值 | 新值 | 说明 |
|---|---|---|---|
| `ScrollSlideDistance` | 46 DIP | **44 DIP** | 整排回弹位移，轻快不晕 |
| `ScrollEnterDistance` | 28 DIP | **24 DIP** | 新相框入场偏移，同步缩短 |
| 衰减系数 | 0.45（每帧剩 45%） | 不变 | 约 6 帧收敛 |

> 这两项用户已选「轻快型（40-50 DIP）」，取 44 / 24 落在区间内。

---

## 7. 图片高度上限

### 7.1 规则

```csharp
// 条子总高 LineHeight = 220 DIP，扣掉 FrameTop(18) + 底部阴影(24) = 42，
// 可用高度约 178 DIP；再按用户设定的百分比取上限。
maxFrameHeight = LineHeight * HeightLimitPercent / 100
```

- 默认 `HeightLimitPercent = 40`（占条子高度的 40%），换算到相框 **约 88 DIP 高**。
- 设置里用 ComboBox 或 Slider，**10% 为一档**，范围 20%~90%。
- 缩略图按 `Fit()` 逻辑**等比缩放，不裁切**：图太高就整体缩小，保证完整可见。
- **不改变**宽度逻辑（宽仍按 200 上限）。

### 7.2 为长截图铺路

长截图（一张图极高）以后进来时，按这个上限缩放会变成一条很窄的细条——那时需要"只显示头部 + 可点开看全图"。本次只把**高度上限**这个约束落地并对图片生效；长截图本身留到下个版本。

### 7.3 影响的代码

- `PegView.MaxFrameHeight` 从常量改成实例字段，由 `LineWindow` 传入（因为它依赖设置）。
- `PegView.Fit()` 用实例上限而不是静态常量。
- 设置修改后**重建条子**（因为已有相框的尺寸不会自动重算）。

---

## 8. 设置界面新增项

在现有设置窗里追加（顺序按逻辑分组）：

| 位置 | 控件 | 绑定 |
|---|---|---|
| 热键区 | 每个热键输入框右侧加「嗅探」按钮 | — |
| 启动区 | CheckBox「开机自动启动」 | `LaunchAtLogin` |
| 行为区 | CheckBox「截图后自动弹出晾衣绳」 | `AutoShowOnScreenshot` |
| 行为区 | CheckBox「复制文本后自动弹出晾衣绳」 | `AutoShowOnCopy` |
| 行为区 | Slider「图片最大高度」20%~90%，10% 一档，带数值标签 | `HeightLimitPercent` |
| 便笺区 | ComboBox 字体 | `NoteFontFamily` |
| 便笺区 | Slider 字号 9~16 | `NoteFontSize` |
| 便笺区 | CheckBox「加粗」/「倾斜」 | `NoteBold` / `NoteItalic` |

窗体会变长，改为可滚动（`ScrollViewer` 包住 `StackPanel`），并分组加小标题。

---

## 9. 版本与兼容

- `Hangline.csproj` `<Version>` → **3.0.0**。
- 设置文件向后兼容：新增字段都有默认值，旧 `settings.json` 读进来不会缺项。
- 删除 region 后的命中行为（分层窗口 alpha 判定）在 v0.2.1 已验证，作为 v3.0 基线。

---

## 10. 测试策略

### Core 可测

- `AppSettings` 新字段默认值（`LaunchAtLogin=false`、`AutoShowOnScreenshot=true`、`AutoShowOnCopy=true`、`HeightLimitPercent=40`、`NoteFontFamily="Microsoft YaHei UI"`、`NoteFontSize=11`、`NoteBold=false`、`NoteItalic=false`）。
- 百分比 → 像素换算（20%/40%/90% 三档）。
- 字号 clamp（9~16）。
- 热键嗅探的修饰键判定抽成纯函数 `HotkeySniffer.TryMake(mods, key)`，覆盖：只有修饰键、只有字母、Ctrl+字母、Ctrl+Alt+F5、Esc 取消。
- 便笺字体是否加粗/倾斜的 `FontWeight`/`FontStyle` 换算。

### UI 手动

- 开机自启：设置开启后查注册表确有值；重启程序验证自启（或手工跑 Run 项命令）。
- 热键嗅探：点按钮 → 按 Ctrl+Shift+X → 输入框出现该文本 → 试注册成功；按被占用组合提示失败。
- 便笺缩小：复制文本，肉眼确认便笺变小且文字可读。
- 自动弹出（两个开关各测一遍）：截图后条子弹/不弹；复制文本后条子弹/不弹；且互不影响。
- 便笺样式：改字体、字号、加粗、倾斜后重建，外观正确变化。
- 滚动距离：滚轮切换照片，位移不夸张。
- 高度上限：截一张竖长图，确认缩略图被等比缩小、不裁切；改设置后重建生效。

---

## 11. 已知取舍

- **嗅探不吞全局键**：只在浮窗获得焦点时抓键，用户在其他窗口按键完全不受影响。代价是必须点按钮才会进入嗅探。
- **高度百分比的上限按条子总高算**，不是可用高度，这样百分比数值直观（40% 就是条子的 40%）。
- **改高度上限要重建条子**：已挂的图不会实时缩放，重建是一次性的闪一下，可接受。

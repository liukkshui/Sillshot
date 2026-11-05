# Hangline（晾图）

> 把截图“晾”在屏幕顶边的 Windows 托盘截图架：按下热键，框选屏幕任意区域，
> 截图会像衣服一样挂在那道绳上，点击即可复制、拖出保存或将它们推回剪贴板。

Hangline 是一款居常驻的截图工具——它挂在系统托盘中，截完图不落地，
而是沿屏幕顶部“晾”成一条相框绳子，想看随时点开、拖出去就用。

## 安装

- **直接运行**：把 `dist/Hangline.exe` 放到任意位置双击即可（无需安装程序）。
- **自己打包**：在仓库根目录执行

  ```powershell
  .\scripts\build.ps1 -Release
  ```

  会产出单文件 `dist/Hangline.exe`（.NET Framework-Dependent，需已装 .NET 10 桌面运行时；
  通常随 Windows App Runtime / .NET Desktop Runtime 附带）。

## 快捷键

| 动作 | 快捷键（可在设置窗修改） |
| --- | --- |
| 截图 | `Ctrl+Alt+S` |
| 显示 / 隐藏晾衣绳 | `Ctrl+Alt+T` |

启动后可这样用：

1. 按截图热键，屏幕上出现冻结画面与框选覆盖层；
2. 拖出矩形框住想截的区域（松拖即截；`Esc` 取消）；
3. 截图自动挂到屏幕顶部的绳上；
4. 之后可一键复制、直接拖进任意窗口 / Explorer、点垃圾桶丢弃、或用 ↔ 撤销。

## 托盘

- 左键点托盘图标：显示 / 隐藏绳子。
- 右键托盘图标：截图、显示/隐藏、撤销移除、设置、退出。

## 临时文件

把截图“拖出”或“打开”时，应用会在

```
%LOCALAPPDATA%\Hangline\cache
```

生成一张 PNG 放到文件系统上（供 Explorer / 资源管理器接收）。这些文件只用于拖放，
**每 24 小时自动清理一次**（每次启动时清掉超过 24 小时的旧文件），无需手动维护；
一般也无需在意——即使残留，也只是一张张 PNG 而已。

## 已知限制

- **HDR 偏灰**：直接抓屏（GDI）拿到的 HDR 画面在部分配置下会偏灰/发白，
  属 GDI 位图管线固有行为。
- **独占全屏不可见**：处于独占全屏（游戏）或演示模式时，无边框置顶的绳子会被盖住，
  此时热区自动禁用，需用热键呼出。
- **拖不进管理员窗口**：默认以普通权限运行（`asInvoker`），UIPI 会阻止把截图
  拖入以管理员身份运行的窗口（记事本 UAC 提升等）。
- **Windows 10 亚克力降级**：本地亚克力后窗（Backdrop）在 Windows 10 上降级为纯色近似，
  完整毛玻璃效果仅 Windows 11。

## 许可

MIT License，见 [LICENSE](LICENSE)。

## 致谢

Hangline 的创意与部分交互设计源自 **Tendedero**——一款同为“把截图晾在绳上”的截图工具，
原始设计与理念见 [github.com/limedeck/tendedero](https://github.com/limedeck/tendedero)。
本项目为独立实现的 Windows 版本，感谢 Tendedero 带来的灵感。
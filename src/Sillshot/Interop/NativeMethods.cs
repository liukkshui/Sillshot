using System.Runtime.InteropServices;

namespace Sillshot.Interop;

internal static class NativeMethods
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    // 底层底板窗口：鼠标点击直接穿透到下面的窗口（输入全归 LineWindow）。
    public const int WS_EX_TRANSPARENT = 0x00000020;

    public const int WM_HOTKEY = 0x0312;

    // 显示器拓扑/分辨率变化。ScreenManager 用它配合 SystemEvents 做 300ms 防抖重建。
    public const int WM_DISPLAYCHANGE = 0x007E;
    // 系统参数变化（含显示缩放）。wParam 携带具体 SPI_*。
    public const int WM_SETTINGCHANGE = 0x001A;
    public const int SPI_SETLOGICALDPIOVERRIDE = 0x009F;

    // 窗口外框只能用物理像素定位：WPF 的 Width/Height 是 DIP，绝不能乘缩放。
    public static readonly IntPtr HWND_TOPMOST = new(-1);
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOSIZE = 0x0001;

    // 条子不再用窗口 region 裁剪：分层窗口按逐像素 alpha 命中，透明处自然穿透、有内容处接收鼠标。
    // WM_MOUSEACTIVATE 单独拦掉，点相框也不激活窗口。
    public const int WM_MOUSEACTIVATE = 0x0021;
    public const int MA_NOACTIVATE = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    /// <summary>物理像素定位/定尺寸；条子和热区的真实外框只由它决定。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    public static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    public static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;
    public const uint SRCCOPY = 0x00CC0020;
    public const uint CAPTUREBLT = 0x40000000;

    // 抓屏路径上的调用都带 SetLastError，失败时能用 Marshal.GetLastWin32Error() 定位原因。
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hdc);

    [DllImport("user32.dll")]
    public static extern int GetSystemMetrics(int index);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int w, int h);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteObject(IntPtr obj);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, uint rop);

    // ---- 长截图零拷贝抓帧：一次性建 DIB Section，之后每帧只 BitBlt 并直接读内存 ----

    public const uint BI_RGB = 0;
    public const uint DIB_RGB_COLORS = 0;

    /// <summary>BITMAPINFOHEADER 固定 40 字节（不含紧随其后的 bmiColors）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;      // 负数 = top-down 行序，内存首行就是屏幕首行，可直接写 BGRA32 位图
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    /// <summary>
    /// 32 位 DIB 不带调色板，bmiColors 只是为了凑齐结构布局；CreateDIBSection 只读头部。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    /// <summary>创建 DIB Section，并把像素内存地址从 ppvBits 交出来（零拷贝读取的入口）。</summary>
    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern IntPtr CreateDIBSection(
        IntPtr hdc, ref BITMAPINFO pbmi, uint usage, out IntPtr ppvBits, IntPtr hSection, uint offset);

    /// <summary>
    /// 把当前批处理的 GDI 命令全部执行完。BitBlt 写 DIB 内存后由 CPU 直接读取前必须调，
    /// 否则可能读到还没落地的旧像素。
    /// </summary>
    [DllImport("gdi32.dll", SetLastError = true)]
    public static extern bool GdiFlush();

    // ---- DPI：冻结帧是物理像素，WPF 几何是 DIP，换算比例只能在显示器上问 ----

    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const int MDT_EFFECTIVE_DPI = 0;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("shcore.dll")]
    public static extern int GetDpiForMonitor(IntPtr monitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>等下一次 DWM 合成完成。隐藏自己的窗口后立刻抓屏时用，防止抓到旧帧。</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    // ---- 全局光标：条子/热区是被 region 裁过的透明分层窗口，
    //      WPF 的 MouseEnter/MouseLeave 在这类窗口上不可靠（裁掉的区域永远不产生 Enter），
    //      自动收起/弹出必须靠 GetCursorPos 自己判断。----

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT pt);

    /// <summary>光标当前所在的物理屏幕坐标，单位是物理像素。</summary>
    public static System.Windows.Point? CursorPhysical()
    {
        if (!GetCursorPos(out var pt)) return null;
        return new System.Windows.Point(pt.X, pt.Y);
    }

    // ---- v0.4.0 长截图的滚轮注入 ----

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    /// <summary>
    /// SendInput 的输入事件。x64 下 Marshal.SizeOf 应为 **40 字节**
    /// （uint type + 4 字节对齐填充 + 32 字节 MOUSEINPUT）；写死 28 会失败，这是经典坑。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public MOUSEINPUT mi;
    }

    public const uint INPUT_MOUSE = 0;
    public const uint MOUSEEVENTF_WHEEL = 0x0800;
    public const int WHEEL_DELTA = 120;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    // SetCursorPos 带 SetLastError：失败时要能用 Marshal.GetLastWin32Error() 说出原因。
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetCursorPos(int x, int y);

    /// <summary>
    /// 光标显示计数器：**引用计数**，show/hide 必须成对，不平衡会让光标永久隐藏。
    /// 返回值是新的计数，正常桌面为 0 或正数。
    /// </summary>
    [DllImport("user32.dll")]
    public static extern int ShowCursor(bool bShow);

    // ---- v0.4.0 自动滚动：判断光标下窗口、把它提到前台 ----

    [DllImport("user32.dll")]
    public static extern IntPtr WindowFromPoint(POINT pt);

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>GetAncestor 的 gaFlags：一路沿父链上溯到顶层窗口（不包含桌面窗口）。</summary>
    public const uint GA_ROOT = 2;

    /// <summary>
    /// 取 <paramref name="hwnd"/> 的根祖先。WindowFromPoint 常返回子控件（浏览器里的渲染子窗），
    /// 只有根祖先才是前台窗口判定的比较对象。
    /// </summary>
    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
}

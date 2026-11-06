using System.Runtime.InteropServices;
using Hangline.Diagnostics;

namespace Hangline.Line;

/// <summary>
/// 全局滚轮钩子：条子窗口是 WS_EX_NOACTIVATE（永不抢焦点），而 Windows 把
/// WM_MOUSEWHEEL 发给**当前前台窗口**而不是鼠标下方的窗口 —— 所以鼠标悬在条子上
/// 滚动时，消息全进了你正在用的那个程序，条子永远收不到。
///
/// 这里用 WH_MOUSE_LL 低级钩子截住滚轮：只有当光标确实落在条子的绳带区域内、
/// 且条子已注册监听时，才把这次滚轮转换成本条子的横向滚动并吞掉；
/// 其余情况一律原样放行，对系统其他程序零影响。
///
/// 注意：低级钩子回调发生在安装钩子的线程（必须是带消息泵的 UI 线程），
/// 且 Windows 对超时的钩子会静默移除，所以回调里绝不做重活——只做坐标判断和派发。
/// </summary>
public sealed class WheelHook : IDisposable
{
    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEWHEEL = 0x020A;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public int X;
        public int Y;
        public int MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    // 必须存字段：否则委托被 GC 回收后钩子回调会指向已释放的地址，直接崩进程。
    private readonly HookProc _proc;
    private IntPtr _hook;
    private bool _disposed;

    /// <summary>
    /// 询问"这个物理坐标处的滚轮要不要归我"。返回 true 表示吞掉并已处理。
    /// 由 LineWindow 提供：只有光标在绳带内、且条子展开可见时才返回 true。
    /// </summary>
    public Func<int, int, bool>? WheelHitTest { get; set; }

    /// <summary>滚轮被吞掉后回调（参数是滚轮增量，正=上滚、负=下滚）。</summary>
    public Action<int>? WheelTurned { get; set; }

    public WheelHook()
    {
        _proc = OnHook;
        // WH_MOUSE_LL 是全局钩子，不需要把回调注入别的进程，因此 hMod 传 IntPtr.Zero。
        // （MSDN 明确：低级鼠标/键盘钩子的 hMod 应为 NULL。）传 exe 模块句柄在单文件
        // 发布下可能拿到无效值，结果是 SetWindowsHookEx 返回非零但钩子并不生效。
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, IntPtr.Zero, 0);
        if (_hook == IntPtr.Zero)
        {
            Log.Error($"滚轮钩子安装失败（Win32 {Marshal.GetLastWin32Error()}），横向滚动将退化为仅拖绳");
        }
        else
        {
            Log.Info("滚轮钩子已安装（仅拦截绳带区域内的滚轮）");
        }
    }

    private IntPtr OnHook(int code, IntPtr wParam, IntPtr lParam)
    {
        // code < 0 表示系统要求直接链下去，绝不能在此时做任何处理。
        if (code >= 0 && wParam.ToInt32() == WM_MOUSEWHEEL && WheelHitTest is not null)
        {
            try
            {
                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if (WheelHitTest(data.X, data.Y))
                {
                    // MouseData 高 16 位是滚轮增量（正数向上）。
                    var delta = (short)(data.MouseData >> 16);
                    WheelTurned?.Invoke(delta);
                    return new IntPtr(1);   // 非 0 = 吞掉这个滚轮，不再传给前台程序
                }
            }
            catch (Exception ex)
            {
                // 钩子里抛异常会打断整个输入链，必须吞掉自己记日志。
                Log.Error("滚轮钩子回调失败", ex);
            }
        }

        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}

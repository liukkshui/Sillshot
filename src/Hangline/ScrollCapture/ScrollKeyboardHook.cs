using System.Runtime.InteropServices;
using Hangline.Diagnostics;

namespace Hangline.ScrollCapture;

/// <summary>
/// 长截图期间的全局键盘钩子（v0.4.0）。
///
/// 为什么需要它：工具条是靠窗口焦点收 A/Enter/Esc 的，但用户**必然**会把光标移到
/// 下面的窗口上去滚动——那一刻焦点就跑到别人那里了，按 A 只会被对方当成文本输入
/// （实测记事本标题出现了 `*` 未保存标记，说明 A 被敲进了文档）。
///
/// 所以改用 WH_KEYBOARD_LL 低级钩子：长截图进行中截住这几个键，不论焦点在哪都能收到；
/// 其余按键一律原样放行，对系统零影响。
///
/// 钩子回调发生在安装它的线程（必须是有消息泵的 UI 线程），且系统会静默移除超时的钩子，
/// 所以回调里绝不做重活——只做按键判断和派发。
/// </summary>
public sealed class ScrollKeyboardHook : IDisposable
{
    private const int WH_KEYBOARD_LL = 13;
    private const int WM_KEYDOWN = 0x0100;
    private const int WM_SYSKEYDOWN = 0x0104;

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT
    {
        public uint VkCode;
        public uint ScanCode;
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

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    // 必须存字段：否则委托被 GC 回收后回调指向已释放地址，直接崩进程。
    private readonly HookProc _proc;
    private IntPtr _hook;
    private bool _disposed;

    private const int VK_A = 0x41;
    private const int VK_RETURN = 0x0D;
    private const int VK_ESCAPE = 0x1B;

    /// <summary>按 A（一键到底）。</summary>
    public Action? AutoRequested { get; set; }

    /// <summary>按 Enter（完成）。</summary>
    public Action? Confirmed { get; set; }

    /// <summary>按 Esc（取消）。</summary>
    public Action? Cancelled { get; set; }

    public bool IsInstalled => _hook != IntPtr.Zero;

    /// <summary>
    /// 是否拦截按键。只在长截图进行中为 true——否则会干扰用户的正常 Ctrl+A 等操作。
    /// 钩子本身常驻安装（装/卸有成本），但按键是否被吞由这个开关决定。
    /// </summary>
    public bool Enabled { get; set; } = true;

    public ScrollKeyboardHook()
    {
        _proc = OnHook;
        // 低级键盘钩子的 hMod 传 NULL（同 WheelHook 的理由：单文件发布下模块句柄可能无效）。
        _hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
        if (_hook == IntPtr.Zero)
        {
            Log.Error($"长截图键盘钩子安装失败（Win32 {Marshal.GetLastWin32Error()}），" +
                      $"A/Enter/Esc 将只能靠工具条焦点");
        }
        else
        {
            Log.Info("长截图键盘钩子已安装（仅 A / Enter / Esc）");
        }
    }

    private IntPtr OnHook(int code, IntPtr wParam, IntPtr lParam)
    {
        // code < 0 表示系统要求直接链下去，绝不能在此时做任何处理。
        if (code >= 0 && Enabled)
        {
            var msg = wParam.ToInt32();
            if (msg == WM_KEYDOWN || msg == WM_SYSKEYDOWN)
            {
                try
                {
                    var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                    var vk = (int)data.VkCode;

                    switch (vk)
                    {
                        case VK_A:
                            // 只有在没有按住 Ctrl/Alt/Shift 时才当作「一键到底」，
                            // 否则 Ctrl+A 这类正常快捷键会被我们吃掉。
                            if (!AnyModifierDown())
                            {
                                AutoRequested?.Invoke();
                                return new IntPtr(1);   // 吞掉
                            }
                            break;

                        case VK_RETURN:
                            Confirmed?.Invoke();
                            return new IntPtr(1);

                        case VK_ESCAPE:
                            Cancelled?.Invoke();
                            return new IntPtr(1);
                    }
                }
                catch (Exception ex)
                {
                    // 钩子里抛异常会打断整个输入链，必须自己吞掉。
                    Log.Error("长截图键盘钩子回调失败", ex);
                }
            }
        }

        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    /// <summary>Ctrl / Alt / Shift / Win 是否有按下的。</summary>
    private static bool AnyModifierDown()
    {
        const int VK_CONTROL = 0x11, VK_MENU = 0x12, VK_SHIFT = 0x10, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
        foreach (var vk in new[] { VK_CONTROL, VK_MENU, VK_SHIFT, VK_LWIN, VK_RWIN })
        {
            if ((GetAsyncKeyState(vk) & 0x8000) != 0) return true;
        }
        return false;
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

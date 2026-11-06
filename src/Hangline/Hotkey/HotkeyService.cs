using System.Runtime.InteropServices;
using System.Windows.Interop;
using Hangline.Core;
using Hangline.Diagnostics;
using Hangline.Interop;

namespace Hangline.Hotkey;

public sealed class HotkeyService : IDisposable
{
    /// <summary>MOD_NOREPEAT：长按组合键只触发一次。</summary>
    private const uint ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly Dictionary<int, (uint Mods, uint Vk)> _registered = new();

    public event Action<int>? Pressed;

    public HotkeyService()
    {
        var p = new HwndSourceParameters("HanglineHotkeySink")
        {
            Width = 0, Height = 0, WindowStyle = 0, ExtendedWindowStyle = 0
        };
        _source = new HwndSource(p);
        _source.AddHook(WndProc);
    }

    public bool Register(int id, string gesture)
    {
        if (!HotkeyGesture.TryParse(gesture, out var mods, out var vk))
        {
            Log.Error($"无法解析热键: {gesture}");
            return false;
        }
        return Register(id, mods, vk);
    }

    public bool Register(int id, uint mods, uint vk)
    {
        // 同一个 id 重新注册前必须先注销，否则旧组合键会继续生效，
        // 而 Pressed 只有一个 id，无法区分是哪一次绑定触发的。
        if (_registered.ContainsKey(id))
        {
            NativeMethods.UnregisterHotKey(_source.Handle, id);
            _registered.Remove(id);
        }

        if (!NativeMethods.RegisterHotKey(_source.Handle, id, mods | ModNoRepeat, vk))
        {
            var err = Marshal.GetLastWin32Error();
            Log.Error($"热键注册失败 id={id} {HotkeyGesture.Format(mods, vk)} 错误码={err}");
            return false;
        }
        _registered[id] = (mods, vk);
        return true;
    }

    public void UnregisterAll()
    {
        foreach (var id in _registered.Keys)
            NativeMethods.UnregisterHotKey(_source.Handle, id);
        _registered.Clear();
    }

    /// <summary>这套组合现在是否已经由本进程注册着（不区分 id）。ModNoRepeat 只是行为标志，不算组合的一部分。</summary>
    public bool IsRegistered(uint mods, uint vk)
    {
        var pure = mods & ~ModNoRepeat;
        foreach (var (registeredMods, registeredVk) in _registered.Values)
            if (registeredVk == vk && (registeredMods & ~ModNoRepeat) == pure) return true;
        return false;
    }

    /// <summary>
    /// 试注册探测：这套组合能不能被系统分配给别人（也就是有没有被**其他程序**占用）。
    /// 成功注册后立刻注销，绝不留占位；本进程已占着的组合直接算可用。
    ///
    /// 刻意**不做** UnregisterAll-then-restore：那会让用户当前热键在探测窗口里短暂失效，
    /// 恢复失败就等于把用户的全局热键弄丢了。而 RegisterHotKey 是按组合全局唯一的，
    /// 唯一会和探测撞车的就是本进程自己的注册 —— 先排除这一种情况后，剩下的失败原因
    /// 必然是别的进程占着，跟自己的注册无关，无需先腾地方。
    /// </summary>
    public bool ProbeAvailable(uint mods, uint vk)
    {
        if (IsRegistered(mods, vk)) return true;

        const int ProbeId = 99;
        if (!NativeMethods.RegisterHotKey(_source.Handle, ProbeId, mods | ModNoRepeat, vk))
        {
            var err = Marshal.GetLastWin32Error();
            Log.Info($"试注册热键失败（已被其他程序占用）: {HotkeyGesture.Format(mods, vk)} 错误码={err}");
            return false;
        }

        // 立刻释放：探测不该占着任何组合键，用户可能马上就要真的保存它。
        NativeMethods.UnregisterHotKey(_source.Handle, ProbeId);
        return true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            Pressed?.Invoke(wParam.ToInt32());
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.Dispose();
    }
}

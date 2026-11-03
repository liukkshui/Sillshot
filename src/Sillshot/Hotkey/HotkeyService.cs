using System.Runtime.InteropServices;
using System.Windows.Interop;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Hotkey;

public sealed class HotkeyService : IDisposable
{
    /// <summary>MOD_NOREPEAT：长按组合键只触发一次。</summary>
    private const uint ModNoRepeat = 0x4000;

    private readonly HwndSource _source;
    private readonly Dictionary<int, (uint Mods, uint Vk)> _registered = new();

    public event Action<int>? Pressed;

    public HotkeyService()
    {
        var p = new HwndSourceParameters("SillshotHotkeySink")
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

using System.Windows.Interop;
using Sillshot.Core;
using Sillshot.Diagnostics;
using Sillshot.Interop;

namespace Sillshot.Hotkey;

public sealed class HotkeyService : IDisposable
{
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
        if (!NativeMethods.RegisterHotKey(_source.Handle, id, mods, vk))
        {
            Log.Error($"热键注册失败 id={id} {HotkeyGesture.Format(mods, vk)}");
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

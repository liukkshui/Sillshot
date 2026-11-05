using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Hangline.Interop;

/// <summary>
/// 给窗口开 Windows 10+ 的亚克力（acrylic）背景。用在底层 BackdropWindow 上：
/// 让深色壁纸模糊透出来，做成"磨砂玻璃"的底板。任何一步失败都返回 false，
/// 调用方退化为纯色背景，绝不抛异常。
/// </summary>
internal static class Acrylic
{
    private const int WCA_ACCENT_POLICY = 19;
    private const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct AccentPolicy
    {
        public int AccentState;
        public int AccentFlags;
        public int GradientColor;
        public int AnimationId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowCompositionAttributeData
    {
        public int Attribute;
        public IntPtr Data;
        public int SizeOfData;
    }

    [DllImport("user32.dll")]
    private static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);

    /// <summary>
    /// 开启亚克力。成功返回 true；任何一步失败（含不支持的环境）返回 false，
    /// 调用方应按纯色处理。
    /// </summary>
    public static bool TryEnable(Window window)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return false;

            var policy = new AccentPolicy
            {
                AccentState = ACCENT_ENABLE_ACRYLICBLURBEHIND,
                GradientColor = unchecked((int)0x99101014)
            };
            var size = Marshal.SizeOf<AccentPolicy>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(policy, ptr, false);
                var data = new WindowCompositionAttributeData
                {
                    Attribute = WCA_ACCENT_POLICY,
                    Data = ptr,
                    SizeOfData = size
                };
                return SetWindowCompositionAttribute(hwnd, ref data) != 0;
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        catch
        {
            return false;
        }
    }
}

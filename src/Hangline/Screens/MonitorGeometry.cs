using Hangline.Core;
using Hangline.Edge;
using Hangline.Interop;
using Forms = System.Windows.Forms;

namespace Hangline.Screens;

/// <summary>
/// 把 WinForms 的 Screen（物理像素）加上该屏的有效 DPI 变成 Core 里的 ScreenGeometry。
/// 这是唯一允许依赖 System.Windows.Forms.Screen 的地方。
/// </summary>
internal static class MonitorGeometry
{
    public static ScreenGeometry For(Forms.Screen screen)
    {
        var b = screen.Bounds;
        var scale = Dpi.ScaleAt(b.Left + b.Width / 2, b.Top + b.Height / 2);
        return new ScreenGeometry(b.Left, b.Top, b.Width, b.Height, scale);
    }

    public static string Describe(Forms.Screen screen, ScreenGeometry g)
    {
        var hotspot = g.PlacementRect(EdgeHotspot.HotspotHeight);
        return $"device={screen.DeviceName} primary={screen.Primary} " +
               $"bounds={g.PhysicalBounds} dpi={g.Scale * 96:0} scale={g.Scale:0.###} " +
               $"dip={g.DipWidth:0.##}x{g.DipHeight:0.##} " +
               $"lineRect={g.PlacementRect(g.DipHeight)} hotspot={hotspot}";
    }
}

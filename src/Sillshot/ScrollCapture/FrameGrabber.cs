using System.Runtime.InteropServices;
using Sillshot.Core.ScrollCapture;
using Sillshot.Interop;

namespace Sillshot.ScrollCapture;

/// <summary>
/// 长截图的零拷贝抓帧器：构造时建一次 DIB Section 并选中一个内存 DC，
/// 之后每帧只做一次 BitBlt，像素直接读 DIB 内存，不再每帧
/// <c>CreateCompatibleBitmap</c> + <c>CreateImageSourceFromHBitmap</c>。
/// <para>
/// <b>非线程安全</b>：GDI 的 DC 与位图对象都不是线程安全的，同一个实例只能在
/// 创建它的那个线程上使用（长截图在 UI 线程的 15fps 定时器里抓帧，符合这个前提）。
/// 多线程各抓各的，请各自 new 一个实例。
/// </para>
/// </summary>
public sealed class FrameGrabber : IDisposable
{
    /// <summary>
    /// 单帧原始像素上限（BGRA 4 字节/像素）：与 <c>ScreenCapture.MaxFrameBytes</c> 同口径，
    /// 约 3 块 4K。长截图的帧是屏幕上一块可视区域，正常远小于这个值；
    /// 超过说明传进来的尺寸不对，硬分配只会把 UI 线程拖进 OOM。
    /// </summary>
    private const long MaxFrameBytes = 160L * 1024 * 1024;

    private readonly int _x;
    private readonly int _y;
    private readonly int _strideBytes;

    private IntPtr _screenDc;
    private IntPtr _memDc;
    private IntPtr _dib;
    private IntPtr _oldBitmap;
    private IntPtr _bits;
    private int _byteLength;
    private bool _disposed;

    /// <summary>抓取屏幕上一块矩形（虚拟屏物理像素）。构造时即失败就抛异常，不会留下半开的句柄。</summary>
    public FrameGrabber(int x, int y, int w, int h)
    {
        ScrollGeometry.ValidateFrameSize(w, h);

        var bytes = (long)w * h * 4;
        if (bytes > MaxFrameBytes)
            throw new ArgumentOutOfRangeException(
                nameof(w),
                $"帧 {w}x{h} 超出单帧上限（{bytes / (1024.0 * 1024.0):F0} MB > {MaxFrameBytes / (1024 * 1024)} MB）");

        _x = x;
        _y = y;
        Width = w;
        Height = h;
        _strideBytes = w * 4;

        var screenDc = NativeMethods.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero)
            throw new InvalidOperationException($"GetDC 失败（Win32 {Marshal.GetLastWin32Error()}）");

        var memDc = IntPtr.Zero;
        var dib = IntPtr.Zero;
        var old = IntPtr.Zero;
        try
        {
            memDc = NativeMethods.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero)
                throw new InvalidOperationException($"CreateCompatibleDC 失败（Win32 {Marshal.GetLastWin32Error()}）");

            // biHeight 取负 → top-down 行序：内存第一行就是屏幕最上面一行，
            // 与 WPF 的 BGRA32 一致，后续可以直接写进 WriteableBitmap，不用倒行。
            var bmi = new NativeMethods.BITMAPINFO
            {
                bmiHeader = new NativeMethods.BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<NativeMethods.BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h,
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = NativeMethods.BI_RGB,
                },
            };

            dib = NativeMethods.CreateDIBSection(
                screenDc, ref bmi, NativeMethods.DIB_RGB_COLORS, out var bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero)
                throw new InvalidOperationException(
                    $"CreateDIBSection {w}x{h} 失败（Win32 {Marshal.GetLastWin32Error()}）");

            old = NativeMethods.SelectObject(memDc, dib);
            if (old == IntPtr.Zero)
            {
                // 选不进 DC 时 DC 还挂着 1x1 的默认位图，BitBlt 照样返回 TRUE、抓出来是黑的。
                throw new InvalidOperationException($"SelectObject 失败（Win32 {Marshal.GetLastWin32Error()}）");
            }

            _screenDc = screenDc;
            _memDc = memDc;
            _dib = dib;
            _oldBitmap = old;
            _bits = bits;
            _byteLength = w * h * 4;
        }
        catch
        {
            // 半开的句柄全部回滚，顺序与 Dispose 一致：先摘位图，再删位图、删 DC、还 DC。
            if (old != IntPtr.Zero) NativeMethods.SelectObject(memDc, old);
            if (dib != IntPtr.Zero) NativeMethods.DeleteObject(dib);
            if (memDc != IntPtr.Zero) NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
            throw;
        }
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>抓取区域左上角的屏幕物理像素 X。</summary>
    public int ScreenX => _x;

    /// <summary>抓取区域左上角的屏幕物理像素 Y。</summary>
    public int ScreenY => _y;

    /// <summary>每行字节数（BGRA 4 字节/像素，top-down，无填充）。</summary>
    public int StrideBytes => _strideBytes;

    /// <summary>
    /// 抓一帧到内部 buffer。返回的 span 直接指向 DIB 内存，<b>只在本帧有效</b>：
    /// 下一次 <see cref="Grab"/> 会覆盖它，<see cref="Dispose"/> 之后立即悬空，调用方不得跨帧持有。
    /// </summary>
    public ReadOnlySpan<byte> Grab()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // CAPTUREBLT 不能省：不带它抓不到 DWM 合成的内容（半透明窗口、分层窗口会被漏掉）。
        if (!NativeMethods.BitBlt(_memDc, 0, 0, Width, Height, _screenDc, _x, _y,
                NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
            throw new InvalidOperationException($"BitBlt 失败（Win32 {Marshal.GetLastWin32Error()}）");

        // GDI 命令是批处理的，BitBlt 返回后像素未必已落到 DIB 内存；CPU 直接读之前必须冲刷。
        if (!NativeMethods.GdiFlush())
            throw new InvalidOperationException($"GdiFlush 失败（Win32 {Marshal.GetLastWin32Error()}）");

        unsafe
        {
            return new ReadOnlySpan<byte>((void*)_bits, _byteLength);
        }
    }

    /// <summary>
    /// 释放顺序：<c>SelectObject</c> 还原 → <c>DeleteObject(dib)</c> → <c>DeleteDC(memDc)</c> → <c>ReleaseDC(screenDc)</c>。
    /// 位图仍被 DC 选中时不能删，DC 与屏幕 DC 也必须按这个层次归还。
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_oldBitmap != IntPtr.Zero)
        {
            NativeMethods.SelectObject(_memDc, _oldBitmap);
            _oldBitmap = IntPtr.Zero;
        }

        if (_dib != IntPtr.Zero)
        {
            NativeMethods.DeleteObject(_dib);
            _dib = IntPtr.Zero;
        }

        if (_memDc != IntPtr.Zero)
        {
            NativeMethods.DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
        }

        if (_screenDc != IntPtr.Zero)
        {
            NativeMethods.ReleaseDC(IntPtr.Zero, _screenDc);
            _screenDc = IntPtr.Zero;
        }

        // 位图删掉后这块内存已经归还，指针必须立刻清空，避免后续误读。
        _bits = IntPtr.Zero;
        _byteLength = 0;
    }
}

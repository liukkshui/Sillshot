namespace Hangline.ScrollCapture;

using System.Runtime.InteropServices;
using Hangline.Core.ScrollCapture;
using Hangline.Interop;

/// <summary>
/// 零拷贝抓帧器（v0.4.0）：构造时建一次 DIB Section，之后每帧只做一次 BitBlt，
/// 像素直接从 DIB 内存读出，不再每帧创建位图。
///
/// <b>非线程安全</b>：GDI DC 与位图都不是线程安全的，同一实例只在创建它的线程上用。
/// </summary>
public sealed class FrameGrabber : IDisposable
{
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

    public FrameGrabber(int x, int y, int w, int h)
    {
        ScrollGeometry.ValidateFrameSize(w, h);
        if ((long)w * h * 4 > MaxFrameBytes)
            throw new ArgumentOutOfRangeException(nameof(w), $"帧 {w}x{h} 超出单帧上限");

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

            // biHeight 取负 → top-down：内存第一行就是屏幕最上面一行，
            // 与 WPF 的 Bgra32 一致，可以直接写进 WriteableBitmap，不用倒行。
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
                throw new InvalidOperationException($"CreateDIBSection {w}x{h} 失败（Win32 {Marshal.GetLastWin32Error()}）");

            old = NativeMethods.SelectObject(memDc, dib);
            if (old == IntPtr.Zero)
                throw new InvalidOperationException($"SelectObject 失败（Win32 {Marshal.GetLastWin32Error()}）");

            _screenDc = screenDc;
            _memDc = memDc;
            _dib = dib;
            _oldBitmap = old;
            _bits = bits;
            _byteLength = w * h * 4;
        }
        catch
        {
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

    /// <summary>每行的字节数（Width * 4）。</summary>
    public int StrideBytes => _strideBytes;

    /// <summary>
    /// 抓一帧。返回的 span 只在本帧有效，下一次 Grab 或 Dispose 后失效。
    /// </summary>
    public ReadOnlySpan<byte> Grab()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // CAPTUREBLT 不能省：否则抓不到 DWM 合成内容（分层窗口会被漏掉）。
        if (!NativeMethods.BitBlt(_memDc, 0, 0, Width, Height, _screenDc, _x, _y,
                NativeMethods.SRCCOPY | NativeMethods.CAPTUREBLT))
            throw new InvalidOperationException($"BitBlt 失败（Win32 {Marshal.GetLastWin32Error()}）");

        // GDI 命令是批处理的：BitBlt 返回 TRUE 不代表像素已落进 DIB 内存，
        // CPU 直接读之前必须冲刷，否则有概率读到上一帧。
        if (!NativeMethods.GdiFlush())
            throw new InvalidOperationException($"GdiFlush 失败（Win32 {Marshal.GetLastWin32Error()}）");

        unsafe
        {
            return new ReadOnlySpan<byte>((void*)_bits, _byteLength);
        }
    }

    /// <summary>把当前帧拷贝进 <paramref name="destination"/>（长度须为 Width*Height*4）。</summary>
    public void GrabInto(byte[] destination)
    {
        var span = Grab();
        if (destination.Length < span.Length)
            throw new ArgumentException("目标缓冲太小", nameof(destination));
        span.CopyTo(destination);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_oldBitmap != IntPtr.Zero) { NativeMethods.SelectObject(_memDc, _oldBitmap); _oldBitmap = IntPtr.Zero; }
        if (_dib != IntPtr.Zero) { NativeMethods.DeleteObject(_dib); _dib = IntPtr.Zero; }
        if (_memDc != IntPtr.Zero) { NativeMethods.DeleteDC(_memDc); _memDc = IntPtr.Zero; }
        if (_screenDc != IntPtr.Zero) { NativeMethods.ReleaseDC(IntPtr.Zero, _screenDc); _screenDc = IntPtr.Zero; }

        _bits = IntPtr.Zero;
        _byteLength = 0;
    }
}

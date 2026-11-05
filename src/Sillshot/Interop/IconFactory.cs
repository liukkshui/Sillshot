using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace Sillshot.Interop;

/// <summary>
/// 生成自绘的托盘图标（精确 16/32 多尺寸 .ico）：一条晾衣绳弧 + 三个小方块（衣物），
/// 替代 Task 1 占位的 SystemIcons.Application。只画圆角方块与弧线，不依赖任何第三方包。
/// </summary>
public static class IconFactory
{
    /// <summary>生成 16x16 + 32x32 两个尺寸的多分辨率图标，交给托盘。</summary>
    public static Icon CreateTrayIcon()
    {
        using var bmp = new Bitmap(32, 32, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            // 晾衣绳：一道从左到右下垂的浅灰圆弧。
            using var ropePen = new Pen(Color.FromArgb(220, 250, 250, 250), 2f)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
            };
            g.DrawArc(ropePen, 5f, 7f, 22f, 9f, 180f, 180f); // 顶部弧

            // 衣物：三个小圆角方块挂在绳下，中间一个颜色略深。
            DrawClothes(g, 8f, 9f, 8f, 9f, Color.FromArgb(110, 180, 255));
            DrawClothes(g, 16f, 7f, 8f, 9f, Color.FromArgb(120, 220, 160));
            DrawClothes(g, 24f, 10f, 7f, 8f, Color.FromArgb(240, 175, 110));
        }

        using var i16 = RenderSize(bmp, 16);
        using var i32 = RenderSize(bmp, 32);
        return CreateMultiResIcon(i16, i32);
    }

    private static void DrawClothes(Graphics g, float x, float y, float w, float h, Color color)
    {
        using var brush = new SolidBrush(color);
        var r = new RectangleF(x, y, w, h);
        using var path = RoundedRect(r, 2f);
        g.FillPath(brush, path);
    }

    private static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static Bitmap RenderSize(Bitmap source, int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            g.DrawImage(source, 0, 0, size, size);
        }
        return bmp;
    }

    private static Icon CreateMultiResIcon(Bitmap i16, Bitmap i32)
    {
        // 先把两张位图压成 PNG（.ico 以 .png 形式内嵌 32bpp 图标，兼容 Vista+）。
        byte[] png16;
        byte[] png32;
        using (var pngStream = new MemoryStream())
        {
            i16.Save(pngStream, ImageFormat.Png);
            png16 = pngStream.ToArray();
        }
        using (var pngStream = new MemoryStream())
        {
            i32.Save(pngStream, ImageFormat.Png);
            png32 = pngStream.ToArray();
        }

        // 布局：ICONDIR（6 字节）+ 每图 DECL（16 字节）→ 图标数据。
        var dataOffset = 6 + 16 * 2;
        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)0);   // 保留
            writer.Write((ushort)1);   // 类型：图标
            writer.Write((ushort)2);   // 图像数
            WriteDirEntry(writer, i16.Width, png16.Length, dataOffset);
            WriteDirEntry(writer, i32.Width, png32.Length, dataOffset + png16.Length);
            writer.Write(png16);
            writer.Write(png32);
        }
        ms.Position = 0;
        return new Icon(ms);
    }

    private static void WriteDirEntry(BinaryWriter writer, int size, int byteCount, int offset)
    {
        writer.Write((byte)(size == 256 ? 0 : size)); // 宽
        writer.Write((byte)(size == 256 ? 0 : size)); // 高
        writer.Write((byte)0);   // 颜色数
        writer.Write((byte)0);   // 保留
        writer.Write((ushort)1); // 颜色平面
        writer.Write((ushort)32);// 每像素位数
        writer.Write(byteCount);
        writer.Write(offset);
    }
}
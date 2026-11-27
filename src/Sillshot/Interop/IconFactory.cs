using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace Sillshot.Interop;

/// <summary>
/// 自绘程序图标：圆角深色底板上，一根下垂的晾衣绳挂着三件小衣物。
///
/// 同一个画法同时供三处使用：
/// - 托盘（16/32）
/// - exe 文件图标（16..256，见 scripts/make-icon）
/// - 窗口标题栏（系统自动从 exe 图标取）
/// 所以画法必须能缩放到任何尺寸而不糊——全部用矢量绘制（路径 + 抗锯齿）。
/// </summary>
public static class IconFactory
{
    // 品牌色：深色底板 + 三件不同颜色的衣物，跟界面里的相框配色呼应。
    private static readonly Color PlateTop = Color.FromArgb(0xFF, 0x2A, 0x2E, 0x3A);
    private static readonly Color PlateBottom = Color.FromArgb(0xFF, 0x16, 0x18, 0x1E);
    private static readonly Color RopeColor = Color.FromArgb(0xFF, 0xD8, 0xDE, 0xE8);

    private static readonly Color[] Clothes =
    {
        Color.FromArgb(0xFF, 0x5B, 0xA8, 0xFF),   // 蓝
        Color.FromArgb(0xFF, 0x5E, 0xD3, 0x92),   // 绿
        Color.FromArgb(0xFF, 0xF0, 0xA0, 0x5C),   // 橙
    };

    /// <summary>托盘用：16 + 32 两档。</summary>
    public static Icon CreateTrayIcon() => CreateIcon(new[] { 16, 32 });

    /// <summary>
    /// 生成多尺寸 .ico 并写盘。exe 图标需要 16..256 一整套，
    /// 否则资源管理器在不同视图下会拿小图硬放大，很糊。
    /// </summary>
    public static void WriteIcoFile(string path, params int[] sizes)
    {
        var target = sizes is { Length: > 0 } ? sizes : new[] { 16, 24, 32, 48, 64, 128, 256 };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, BuildIco(target));
    }

    /// <summary>生成多尺寸 Icon 对象（托盘/运行时用）。</summary>
    public static Icon CreateIcon(params int[] sizes)
    {
        var target = sizes is { Length: > 0 } ? sizes : new[] { 16, 32 };
        using var ms = new MemoryStream(BuildIco(target));
        return new Icon(ms);
    }

    /// <summary>按 ICO 容器格式拼出完整字节：头 + 每个尺寸的目录项 + PNG 数据。</summary>
    private static byte[] BuildIco(IReadOnlyList<int> sizes)
    {
        var pngs = new List<byte[]>(sizes.Count);
        foreach (var size in sizes)
        {
            using var bmp = Render(size);
            using var pngStream = new MemoryStream();
            bmp.Save(pngStream, ImageFormat.Png);
            pngs.Add(pngStream.ToArray());
        }

        var headerSize = 6 + 16 * sizes.Count;
        using var ms = new MemoryStream();
        using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)0);            // 保留
            writer.Write((ushort)1);            // 类型：图标
            writer.Write((ushort)sizes.Count);  // 图像数

            var offset = headerSize;
            for (var i = 0; i < sizes.Count; i++)
            {
                WriteDirEntry(writer, sizes[i], pngs[i].Length, offset);
                offset += pngs[i].Length;
            }

            foreach (var png in pngs) writer.Write(png);
        }

        return ms.ToArray();
    }

    /// <summary>在给定边长上绘制整枚图标。所有坐标按 32×32 设计，再等比缩放。</summary>
    private static Bitmap Render(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Color.Transparent);

        // 小尺寸（≤20px）用"简化版"：去边距、衣物占满、不画夹子和高光。
        // 16px 下连夹子有 1px 都不到，画了只会糊成一团脏点。
        var small = size <= 20;

        // 统一缩放：设计稿是 32×32，大图标按倍数放大、小图标按倍数缩小。
        var k = size / 32f;
        g.ScaleTransform(k, k);

        // 1) 圆角深色底板。小图不留边，尽量让内容占满像素。
        var inset = small ? 0f : 1.5f;
        using (var plate = RoundedRect(new RectangleF(inset, inset, 32 - inset * 2, 32 - inset * 2),
                   small ? 5f : 7f))
        using (var brush = new LinearGradientBrush(
                   new RectangleF(0, 0, 32, 32), PlateTop, PlateBottom, 90f))
        {
            g.FillPath(brush, plate);
        }

        // 2) 绳子：一条从上沿垂下、两端被拉住的弧。
        using (var ropePen = new Pen(RopeColor, small ? 1.9f : 1.3f)
               {
                   StartCap = LineCap.Round,
                   EndCap = LineCap.Round,
               })
        {
            using var rope = new GraphicsPath();
            rope.AddBezier(
                new PointF(5f, 7.5f),
                new PointF(10f, 15.5f),
                new PointF(22f, 15.5f),
                new PointF(27f, 7.5f));
            g.DrawPath(ropePen, rope);
        }

        // 3) 三件衣物：挂在线下方，各自顶边贴着绳的弧线。
        if (small)
        {
            // 简化版：更大、更靠中间，凑成一眼能认出的三个色点。
            DrawClothes(g, 5.6f, 10.5f, 7.0f, 8.5f, Clothes[0]);
            DrawClothes(g, 12.6f, 12.6f, 6.8f, 8.2f, Clothes[1]);
            DrawClothes(g, 19.6f, 10.3f, 7.0f, 8.5f, Clothes[2]);
        }
        else
        {
            DrawClothes(g, 7.4f, 10.8f, 5.4f, 6.2f, Clothes[0]);
            DrawClothes(g, 13.4f, 12.6f, 5.2f, 6.0f, Clothes[1]);
            DrawClothes(g, 19.2f, 10.6f, 5.4f, 6.2f, Clothes[2]);

            // 高光只在能看清的尺寸上画。
            using var highlight = new SolidBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            g.FillPath(highlight, RoundedRect(new RectangleF(7.4f, 10.8f, 5.4f, 2.1f), 1.5f));
            g.FillPath(highlight, RoundedRect(new RectangleF(13.4f, 12.6f, 5.2f, 2.0f), 1.5f));
            g.FillPath(highlight, RoundedRect(new RectangleF(19.2f, 10.6f, 5.4f, 2.1f), 1.5f));

            // 5) 夹子：每件衣物顶部一枚小圆角扣，压在绳上——这样才像"挂在绳上"。
            using var clipBrush = new SolidBrush(Color.FromArgb(0xFF, 0xF2, 0xF2, 0xF6));
            g.FillPath(clipBrush, RoundedRect(new RectangleF(9.9f, 9.4f, 1.6f, 2.4f), 0.7f));
            g.FillPath(clipBrush, RoundedRect(new RectangleF(15.6f, 11.2f, 1.6f, 2.4f), 0.7f));
            g.FillPath(clipBrush, RoundedRect(new RectangleF(21.5f, 9.2f, 1.6f, 2.4f), 0.7f));
        }

        return bmp;
    }

    private static void DrawClothes(Graphics g, float x, float y, float w, float h, Color color)
    {
        using var brush = new SolidBrush(color);
        using var path = RoundedRect(new RectangleF(x, y, w, h), 1.6f);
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

    private static void WriteDirEntry(BinaryWriter writer, int size, int byteCount, int offset)
    {
        // ICO 里 256 宽高要写成 0；其余直接写像素数。
        writer.Write((byte)(size >= 256 ? 0 : size));   // 宽
        writer.Write((byte)(size >= 256 ? 0 : size));   // 高
        writer.Write((byte)0);                          // 调色板数
        writer.Write((byte)0);                          // 保留
        writer.Write((ushort)1);                        // 颜色平面
        writer.Write((ushort)32);                       // 位深
        writer.Write(byteCount);
        writer.Write(offset);
    }
}

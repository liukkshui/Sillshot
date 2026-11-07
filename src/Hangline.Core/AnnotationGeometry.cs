namespace Hangline.Core;

/// <summary>轻量二维点（避免 Core 依赖 WPF 的 System.Windows.Point）。</summary>
public readonly record struct Vec2(double X, double Y);

/// <summary>一个马赛克色块（像素坐标）。</summary>
public readonly record struct MosaicTile(int X, int Y, int Width, int Height);

/// <summary>马赛克块划分结果：块列表 + 每行块数 + 行数。</summary>
public sealed record MosaicTilesResult(
    IReadOnlyList<MosaicTile> Tiles, int PerRow, int Rows);

/// <summary>箭头头部的三个顶点：尖端 + 两个底点。</summary>
public readonly record struct ArrowHead(
    double TipX, double TipY,
    double Base1X, double Base1Y,
    double Base2X, double Base2Y);

/// <summary>
/// 标注工具的纯几何计算（v0.3.2）：不依赖 WPF，可脱离 UI 单测。
/// 编辑器 UI 层拿到结果后负责绘制。
/// </summary>
public static class MosaicTiles
{
    /// <summary>
    /// 把一个矩形切成若干块（用于马赛克）。块会裁剪到矩形边界，
    /// 右/下边缘允许出现不足一整块的残块。
    /// </summary>
    public static MosaicTilesResult Compute(int x, int y, int width, int height, int blockSize)
    {
        if (width <= 0 || height <= 0 || blockSize <= 0)
        {
            return new MosaicTilesResult(Array.Empty<MosaicTile>(), 0, 0);
        }

        var perRow = (width + blockSize - 1) / blockSize;     // 向上取整
        var rows = (height + blockSize - 1) / blockSize;
        var tiles = new List<MosaicTile>(perRow * rows);

        for (var row = 0; row < rows; row++)
        {
            var tileY = y + row * blockSize;
            var tileH = Math.Min(blockSize, height - row * blockSize);
            if (tileH <= 0) continue;

            for (var col = 0; col < perRow; col++)
            {
                var tileX = x + col * blockSize;
                var tileW = Math.Min(blockSize, width - col * blockSize);
                if (tileW <= 0) continue;

                tiles.Add(new MosaicTile(tileX, tileY, tileW, tileH));
            }
        }

        return new MosaicTilesResult(tiles, perRow, rows);
    }
}

/// <summary>箭头的头部三角形几何。</summary>
public static class ArrowGeometry
{
    /// <summary>
    /// 给定起点/终点与头部长度、张角，算出头部三角形的三个顶点。
    /// 尖端落在终点上，两个底点从终点沿反方向张开 <paramref name="headAngleDeg"/> 半角。
    /// </summary>
    public static ArrowHead Head(
        double fromX, double fromY, double toX, double toY,
        double headLength, double headAngleDeg)
    {
        var dx = toX - fromX;
        var dy = toY - fromY;
        var len = Math.Sqrt(dx * dx + dy * dy);

        if (len < 1e-9)
        {
            // 零长度箭头：退化成一个点，别算出 NaN。
            return new ArrowHead(toX, toY, toX, toY, toX, toY);
        }

        // 单位方向（从起点指向终点）。
        var ux = dx / len;
        var uy = dy / len;

        // 从终点往回退 headLength 得到底边中点。
        var baseMidX = toX - ux * headLength;
        var baseMidY = toY - uy * headLength;

        // 垂直于主轴的半宽：headLength * tan(半角)。
        var half = Math.Tan(headAngleDeg * Math.PI / 180.0) * headLength;
        // 法向量（顺时针转 90°）。
        var nx = -uy;
        var ny = ux;

        return new ArrowHead(
            toX, toY,
            baseMidX + nx * half, baseMidY + ny * half,
            baseMidX - nx * half, baseMidY - ny * half);
    }
}

/// <summary>自由画笔的点序列处理。</summary>
public static class StrokePoints
{
    /// <summary>
    /// 简化画笔轨迹：去掉连续重复点，并在间距超过 <paramref name="minSpacing"/>
    /// 的相邻点之间线性插值，避免快速拖动时轨迹变成断断续续的线段。
    /// </summary>
    public static IReadOnlyList<Vec2> Simplify(IReadOnlyList<Vec2> raw, double minSpacing)
    {
        if (raw.Count == 0) return Array.Empty<Vec2>();
        if (raw.Count == 1) return new[] { raw[0] };

        var result = new List<Vec2>(raw.Count) { raw[0] };

        var last = raw[0];
        for (var i = 1; i < raw.Count; i++)
        {
            var p = raw[i];
            var dx = p.X - last.X;
            var dy = p.Y - last.Y;
            var dist = Math.Sqrt(dx * dx + dy * dy);

            if (dist < 1e-9) continue;   // 重复点

            if (minSpacing > 0 && dist > minSpacing)
            {
                // 在 last → p 之间按 minSpacing 补点。
                var steps = (int)Math.Floor(dist / minSpacing);
                for (var s = 1; s <= steps; s++)
                {
                    var t = s * minSpacing / dist;
                    if (t >= 1.0) break;
                    result.Add(new Vec2(last.X + dx * t, last.Y + dy * t));
                }
            }

            result.Add(p);
            last = p;
        }

        return result;
    }
}

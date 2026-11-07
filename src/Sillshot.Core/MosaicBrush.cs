namespace Sillshot.Core;

/// <summary>笔刷马赛克的结果：覆盖的块 + 整体包围盒。</summary>
public sealed record MosaicBrushResult(IReadOnlyList<MosaicTile> Tiles, Rect2 Bounds);

/// <summary>轻量矩形（避免 Core 依赖 WPF 的 Rect）。</summary>
public readonly record struct Rect2(double X, double Y, double Width, double Height);

/// <summary>
/// 涂抹式马赛克（v0.3.2 微信风格）：沿着鼠标轨迹，把笔刷半径内的区域块化。
///
/// 与「拖一个矩形框块化」的区别：用户可以像用橡皮一样来回涂，只马赛克涂过的地方。
/// 实现上把轨迹上的每个点按笔刷半径扩成方块，再把方块对齐到 blockSize 网格并去重。
/// </summary>
public static class MosaicBrush
{
    /// <summary>
    /// 计算轨迹覆盖的马赛克块。
    /// </summary>
    /// <param name="path">笔迹点序列（图像像素坐标）。</param>
    /// <param name="radius">笔刷半径（像素）。</param>
    /// <param name="blockSize">马赛克块边长（像素）。</param>
    public static MosaicBrushResult ComputeTiles(
        IReadOnlyList<Vec2> path, double radius, int blockSize)
    {
        if (path.Count == 0 || blockSize <= 0)
        {
            return new MosaicBrushResult(Array.Empty<MosaicTile>(), new Rect2(0, 0, 0, 0));
        }

        var r = Math.Max(0.0, radius);

        // 按 blockSize 网格收集块坐标（对齐到网格，天然去重）。
        var seen = new HashSet<(int, int)>();
        var tiles = new List<MosaicTile>();

        // 先把轨迹用线性插值加密：笔迹点之间可能有几十像素的空隙（鼠标采样间隔、
        // 快速划动），只按原始点取块会漏掉中间一大段，涂出来的马赛克是断续的几坨。
        var dense = Densify(path, step: Math.Max(1.0, blockSize / 2.0));

        foreach (var p in dense)
        {
            // 该点覆盖的网格范围：以点为中心、半径 r 的正方形。
            var gx0 = (int)Math.Floor((p.X - r) / blockSize);
            var gx1 = (int)Math.Floor((p.X + r) / blockSize);
            var gy0 = (int)Math.Floor((p.Y - r) / blockSize);
            var gy1 = (int)Math.Floor((p.Y + r) / blockSize);

            for (var gy = gy0; gy <= gy1; gy++)
            {
                for (var gx = gx0; gx <= gx1; gx++)
                {
                    if (!seen.Add((gx, gy))) continue;
                    tiles.Add(new MosaicTile(gx * blockSize, gy * blockSize, blockSize, blockSize));
                }
            }
        }

        if (tiles.Count == 0)
        {
            return new MosaicBrushResult(tiles, new Rect2(0, 0, 0, 0));
        }

        var minX = tiles.Min(t => t.X);
        var minY = tiles.Min(t => t.Y);
        var maxX = tiles.Max(t => t.X + t.Width);
        var maxY = tiles.Max(t => t.Y + t.Height);

        return new MosaicBrushResult(
            tiles,
            new Rect2(minX, minY, Math.Max(1, maxX - minX), Math.Max(1, maxY - minY)));
    }

    /// <summary>
    /// 把轨迹按 <paramref name="step"/> 加密：相邻点之间线性插值补点，
    /// 保证快速划动时中间不会漏涂。
    /// </summary>
    private static List<Vec2> Densify(IReadOnlyList<Vec2> path, double step)
    {
        if (path.Count <= 1 || step <= 0) return path.ToList();

        var result = new List<Vec2>(path.Count) { path[0] };
        for (var i = 1; i < path.Count; i++)
        {
            var a = path[i - 1];
            var b = path[i];
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            var dist = Math.Sqrt(dx * dx + dy * dy);

            if (dist <= step || dist < 1e-9)
            {
                result.Add(b);
                continue;
            }

            var steps = (int)Math.Floor(dist / step);
            for (var s = 1; s <= steps; s++)
            {
                var t = s * step / dist;
                if (t >= 1.0) break;
                result.Add(new Vec2(a.X + dx * t, a.Y + dy * t));
            }
            result.Add(b);
        }
        return result;
    }
}

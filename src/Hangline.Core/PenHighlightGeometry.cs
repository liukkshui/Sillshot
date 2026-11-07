namespace Hangline.Core;

/// <summary>
/// 画笔高亮的遮罩几何（v0.4.1 Task 11）。
///
/// 语义与 <see cref="SpotlightMask"/> 是同一条：**选区之外压暗、选区保持明亮**
/// （不是给轨迹涂色）。区别只在「洞」的形状——聚光灯的洞是矩形/椭圆，
/// 画笔高亮的洞是**一条带**（轨迹 + 笔刷半径）。
///
/// 三个成员对应三件不同的事，都在 Core 里可单测：
/// - <see cref="BandContains"/>：**点级语义**（一个点是否落在带上），与
///   <see cref="SpotlightMask.HoleContains"/> 同一角色——把语义写成可单测的纯函数；
/// - <see cref="Tiles"/>：**块级覆盖**，与涂抹式马赛克逐块一致（供 <c>Bounds</c>
///   与「太小的误点」判据用）；
/// - <see cref="DimOutsideBand"/>：**像素级**压暗（真正把图改成「带亮、其余暗」）。
///
/// ⚠ **为什么不用「外框 + 每个块矩形」的 EvenOdd <c>GeometryGroup</c>**：
/// 一条 1000px 轨迹、半径 14、块 9 会产生 300+ 个块，300+ 个子几何的 EvenOdd
/// 每次重绘都要重算，拖动时明显卡。更关键的是**块的边缘是阶梯状的**：
/// 块对齐到 9px 网格，亮区会比笔刷宽出最多一个块（实测半径 10 的带，块 9，
/// 7px 外的像素只因落在同一网格格内就被算作亮）。所以块集**不参与像素处理**，
/// 只用于 <c>Bounds</c>；真正的边界交给精确的「点到线段距离 ≤ 半径」判定。
/// </summary>
public static class PenHighlightMask
{
    /// <summary>
    /// 判断点 (px, py) 是否落在带上（带 = 轨迹上每点为圆心、半径 r 的圆的并集）。
    ///
    /// 实现是「到每条线段的最短距离 ≤ r」，不是「轨迹上每个点画一个圆」——
    /// 后者在快速拖动（点间距几十像素）时会漏掉两点之间的空隙。
    ///
    /// 退化输入一律返回 false（宁可压暗也不要算出 NaN）：
    /// 空轨迹、半径 ≤ 0 / NaN、点坐标 NaN。
    /// </summary>
    public static bool BandContains(
        IReadOnlyList<Vec2> path, double radius, double px, double py)
    {
        // !(r > 0) 而不是 r <= 0：NaN 参与比较恒为 false，只有取反拦得住。
        if (!(radius > 0) || !double.IsFinite(px) || !double.IsFinite(py)) return false;
        if (path.Count == 0) return false;

        var r2 = radius * radius;

        // 单点轨迹：退化成一个圆。
        if (path.Count == 1)
        {
            return SquaredDistanceToPoint(path[0], px, py) <= r2;
        }

        for (var i = 1; i < path.Count; i++)
        {
            if (SquaredDistanceToSegment(path[i - 1], path[i], px, py) <= r2) return true;
        }
        return false;
    }

    /// <summary>
    /// 带覆盖的块集：直接沿用涂抹式马赛克的块划分。
    ///
    /// **为什么复用而不是另写一套**：两者的覆盖范围本来就是同一个东西
    /// （轨迹 + 半径 + 同一套块网格）。另写一套的唯一结果是"马赛克涂到的块"
    /// 与"高亮保亮的块"错位半格，用户会觉得工具在不同步。
    ///
    /// 注意它**只用于 <c>Bounds</c> 与"太小的误点"判据**：块边界是 9px 网格，
    /// 直接当亮区边缘会呈阶梯状并最多外扩一个块（详见类注释）。
    /// </summary>
    public static IReadOnlyList<MosaicTile> Tiles(
        IReadOnlyList<Vec2> path, double radius, int blockSize) =>
        MosaicBrush.ComputeTiles(path, radius, blockSize).Tiles;

    /// <summary>
    /// 把带**以外**的像素压暗，带以内的像素**逐字节不动**（这才是「保持明亮」）。
    ///
    /// 实现 = 简报选型 (b)：**先把整张图压暗，再把带内的像素按原色拷回去**。
    /// 对象就是这个 <paramref name="pixels"/> 数组——压暗时跳过带内像素，
    /// 等价于"先压暗再拷回"，但少一遍拷贝。
    ///
    /// 选 (b) 而不是 (a) <c>PushOpacityMask</c> 或 (c) <c>EvenOdd</c> 几何组：
    /// 1. **与轨迹长度无关的稳定性**：几何挖洞要 300+ 个子几何（见类注释），
    ///    像素法只是一遍 O(宽×高) 扫描 + 各线段包围盒内的距离计算。
    /// 2. **边缘精确、无抗锯齿二次压暗**：矢量 EvenOdd 挖洞的洞边缘有半透明像素，
    ///    再叠暗幕会出现一圈"灰边"（洞边上被压暗两次）。像素法是逐像素 0/1 判定，
    ///    边界干净，探针能直接给出"带内 255 / 带外 21"这种字节级证据。
    ///
    /// <paramref name="pixels"/> 是 Bgra32 交错数组，长度必须 ≥ width*height*4。
    /// <paramref name="opacity"/> 走 <see cref="SpotlightMask.ClampOpacity"/>
    /// （与聚光灯同一夹取，用户看到的暗度一致）。
    ///
    /// 返回被压暗的像素数（探针与单测用）。
    /// 退化输入（缓冲不够、宽高/块大小非法、空轨迹、opacity=0）返回 0，不改任何像素。
    /// </summary>
    public static int DimOutsideBand(
        byte[] pixels, int width, int height,
        IReadOnlyList<Vec2> path, double radius, int blockSize,
        byte dimB, byte dimG, byte dimR, double opacity)
    {
        if (pixels.Length < (long)width * height * 4) return 0;
        if (width <= 0 || height <= 0 || blockSize <= 0) return 0;

        var op = SpotlightMask.ClampOpacity(opacity);
        if (op <= 0) return 0;                       // 不压暗 = 无操作

        // 没有带就没有"保亮区"。**不动像素**是刻意的：一个"给整图压暗"的空标注
        // 等于用户什么都没画却把图变暗了，宁可什么都不做。
        if (path.Count == 0 || !(radius > 0) || double.IsNaN(radius)) return 0;
        if (Tiles(path, radius, blockSize).Count == 0) return 0;

        // 1) 精确带 → 位图。只在「线段包围盒外扩半径」的范围里算距离，
        //    所以代价是各线段包围盒面积之和，与轨迹长度线性相关、与整图尺寸无关。
        var band = new bool[(long)width * height];
        var r2 = radius * radius;
        var segCount = path.Count == 1 ? 1 : path.Count - 1;

        for (var s = 0; s < segCount; s++)
        {
            // 单点轨迹的第 0 段退化成"点-点"，SquaredDistanceToSegment 走点分支。
            var a = path[s];
            var b = path[path.Count == 1 ? 0 : s + 1];

            // NaN 坐标直接跳过（不让它污染索引进而越界）。
            if (!double.IsFinite(a.X) || !double.IsFinite(a.Y)
                || !double.IsFinite(b.X) || !double.IsFinite(b.Y))
            {
                continue;
            }

            var x0 = (int)Math.Floor(Math.Min(a.X, b.X) - radius);
            var x1 = (int)Math.Ceiling(Math.Max(a.X, b.X) + radius);
            var y0 = (int)Math.Floor(Math.Min(a.Y, b.Y) - radius);
            var y1 = (int)Math.Ceiling(Math.Max(a.Y, b.Y) + radius);

            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            x1 = Math.Min(width - 1, x1);
            y1 = Math.Min(height - 1, y1);

            for (var y = y0; y <= y1; y++)
            {
                var rowBase = (long)y * width;
                for (var x = x0; x <= x1; x++)
                {
                    // 像素中心取 (x, y)：屏幕坐标本来就是像素左上角，亚像素偏差可忽略。
                    if (SquaredDistanceToSegment(a, b, x, y) > r2) continue;
                    band[rowBase + x] = true;
                }
            }
        }

        // 2) 逐像素：带内跳过（一个字节都不动），带外压暗。
        var changed = 0;
        for (var y = 0; y < height; y++)
        {
            var rowBase = (long)y * width;
            var rowStart = y * width * 4;

            for (var x = 0; x < width; x++)
            {
                if (band[rowBase + x]) continue;      // 带内：保持明亮

                var i = rowStart + x * 4;

                // 线性混合：源色 * (1-op) + 暗色 * op（与叠一层 alpha=op 的暗幕等价）。
                pixels[i] = Blend(pixels[i], dimB, op);
                pixels[i + 1] = Blend(pixels[i + 1], dimG, op);
                pixels[i + 2] = Blend(pixels[i + 2], dimR, op);
                changed++;
            }
        }

        return changed;
    }

    private static byte Blend(byte src, byte dim, double opacity) =>
        (byte)Math.Clamp((int)Math.Round(src * (1.0 - opacity) + dim * opacity), 0, 255);

    private static double SquaredDistanceToPoint(Vec2 a, double px, double py)
    {
        var dx = px - a.X;
        var dy = py - a.Y;
        return dx * dx + dy * dy;
    }

    /// <summary>点 (px,py) 到线段 ab 的最短距离平方（投影夹在 [0,1] 内）。</summary>
    private static double SquaredDistanceToSegment(Vec2 a, Vec2 b, double px, double py)
    {
        var abx = b.X - a.X;
        var aby = b.Y - a.Y;
        var len2 = abx * abx + aby * aby;

        // 退化线段（两点重合）：直接按点算，别做除零。
        if (len2 < 1e-12) return SquaredDistanceToPoint(a, px, py);

        var t = ((px - a.X) * abx + (py - a.Y) * aby) / len2;
        t = Math.Clamp(t, 0.0, 1.0);

        var dx = px - (a.X + abx * t);
        var dy = py - (a.Y + aby * t);
        return dx * dx + dy * dy;
    }
}

namespace Hangline.Core;

/// <summary>
/// 平铺水印的一块落点（v0.4.1 Task 10）：<see cref="X"/>/<see cref="Y"/> 是文字**左上角**
/// 在图上的位置（原图像素）。文字本身由渲染层画，这里只算"往哪贴"。
/// </summary>
public readonly record struct WatermarkTile(double X, double Y);

/// <summary>
/// 平铺水印的落点计算（v0.4.1 Task 10）：纯逻辑，不引 WPF。
///
/// **为什么不做「把整张图旋转后在外接矩形里铺」**：那样斜 45° 时落点会跑到图外一大圈
/// （400×300 从 16 个变成 35 个，其中一半在图外被 <c>RenderTargetBitmap</c> 裁掉），
/// 而且落点数随角度暴涨、没法预估上限。这里改成「图内行列网格 + 按角度错行」：
/// 落点数恒为 <c>cols × rows</c>、每个落点都在图内，斜向效果由**文字自身的旋转**
/// （渲染层）与逐行错位共同产生——这也是截图工具里最常见的片头水印样式。
///
/// **上限（Critical）**：间距小到 1px 时 400×300 图会算出 120000 个落点，
/// 每个都要建一个 TextBlock，直接把图糊死。所以超过 <c>maxTiles</c> 时**按比例把两个
/// 步长一起放大**（而不是只取前 N 个）：铺满全图、只是更稀疏。
/// </summary>
public static class WatermarkGeometry
{
    /// <summary>默认落点上限（简报指定 400）。</summary>
    public const int DefaultMaxTiles = 400;

    /// <summary>角度小于这个值（度）时视为正交网格，不做逐行错位。</summary>
    private const double OrthogonalAngleEpsilon = 0.1;

    /// <summary>
    /// 计算斜向平铺的水印落点。
    /// </summary>
    /// <param name="imageWidth">图宽（像素）。</param>
    /// <param name="imageHeight">图高（像素）。</param>
    /// <param name="stepX">相邻水印的水平间距（像素）。</param>
    /// <param name="stepY">相邻水印的垂直间距（像素）。</param>
    /// <param name="angleDeg">斜向角度（-45 常见，只影响逐行错位量）。</param>
    /// <param name="maxTiles">落点上限，防止超小间距把图糊死。</param>
    public static IReadOnlyList<WatermarkTile> Tiles(
        int imageWidth, int imageHeight,
        double stepX, double stepY, double angleDeg, int maxTiles = DefaultMaxTiles)
    {
        // 图尺寸 / 步长 / 上限非法 → 空（宁可什么都不画，也不要除零或死循环）。
        if (!(imageWidth > 0) || !(imageHeight > 0)) return Array.Empty<WatermarkTile>();
        if (!(stepX > 0) || !(stepY > 0)) return Array.Empty<WatermarkTile>();
        if (!double.IsFinite(stepX) || !double.IsFinite(stepY)) return Array.Empty<WatermarkTile>();
        if (maxTiles <= 0) return Array.Empty<WatermarkTile>();

        // NaN 角度当 0（正交），±∞ 也当 0：错行量算出来会是 NaN，宁可老实平铺。
        if (!double.IsFinite(angleDeg)) angleDeg = 0.0;

        var cols = Math.Max(1, (int)Math.Ceiling(imageWidth / stepX));
        var rows = Math.Max(1, (int)Math.Ceiling(imageHeight / stepY));

        // ---- 上限：按比例同时放大两个步长，保持"铺满全图" ----
        // 迭代是必要的：ceil 让"按比例放大"不精确（放大 1.5 倍未必让 cols 正好降下来），
        // 但每次至少 ×1.05，最多 64 轮必然收敛到 cols = rows = 1。
        var guard = 0;
        while ((long)cols * rows > maxTiles && guard++ < 64)
        {
            var k = Math.Sqrt((double)cols * rows / maxTiles);
            var grow = Math.Max(1.05, k);
            stepX *= grow;
            stepY *= grow;
            cols = Math.Max(1, (int)Math.Ceiling(imageWidth / stepX));
            rows = Math.Max(1, (int)Math.Ceiling(imageHeight / stepY));
        }

        // 极端情形（浮点把 ceil 拖住）硬截断：宁可比上限少，绝不允许糊死。
        var total = (long)cols * rows;
        if (total > maxTiles)
        {
            cols = Math.Max(1, (int)Math.Min(cols, maxTiles));
            rows = Math.Max(1, (int)Math.Min(rows, Math.Max(1, maxTiles / cols)));
        }

        // ---- 逐行错位：角度越陡，相邻两行横向错开得越多 ----
        // cot(angle)：-45° 时每行错开一整个 stepY（砖块式斜向排列），
        // 接近 0° 时错位量趋于无穷 → 视为正交，错位 0。
        var rowShift = 0.0;
        if (Math.Abs(angleDeg) > OrthogonalAngleEpsilon)
        {
            var rad = angleDeg * Math.PI / 180.0;
            var tan = Math.Tan(rad);
            if (Math.Abs(tan) > 1e-9) rowShift = stepY / tan;
        }

        var tiles = new List<WatermarkTile>(cols * rows);
        for (var row = 0; row < rows; row++)
        {
            // 行的纵向位置按 "行号 × 步长"，从 0 开始（正交时正好是 0, stepY, 2·stepY …）。
            var y = row * stepY;
            // 横向整体错开，再用模运算绕回图内：这样每行都从图左缘开始铺，
            // 既不会飞出图外，也不会在左缘留一条空洞。
            var shift = rowShift * row;
            for (var col = 0; col < cols; col++)
            {
                var x = col * stepX + shift;

                // 模到 [0, imageWidth)：浮点负值也要绕回正区间（C# 的 % 会留负号）。
                var spanX = imageWidth;
                x %= spanX;
                if (x < 0) x += spanX;

                // 纵向理论上永远在图内（rows × stepY 可能略微超过图高），
                // 但落点超出图高就等于画在看不见的地方，直接不生成。
                if (!(y >= 0) || y >= imageHeight) continue;

                tiles.Add(new WatermarkTile(x, y));
            }
        }

        return tiles;
    }
}

namespace Sillshot.Core.Physics;

/// <summary>
/// 两端固定的绳子的悬垂形状（用抛物线近似悬链线，视觉上足够）。
/// 最大下垂量由"挂载物总重量"决定：
///   maxSag = baseSag * (1 + weight / capacity) * widthFactor
/// SagAt 给出绳上任意 x 处的下垂量：中段最深，两端 0（抛物线形）。
/// </summary>
public static class SuspensionLine
{
    /// <summary>
    /// 计算最大下垂量。
    /// 空绳（weight=0）恒为 baseSag（无挂载时自重不变、不随跨度缩放，见 ZeroWeightUsesBaseSag）；
    /// 有挂载时下垂随重量线性增长，并随跨度按比例放大（上限压在 2000 宽度）。
    /// </summary>
    public static double MaxSag(double width, double weight, double baseSag, double capacity)
    {
        if (width <= 0) return 0;
        var factor = 1.0 + weight / Math.Max(1, capacity);
        // 跨度越大下垂越多（与宽度成正比），但限制一下避免极端值。
        var widthFactor = weight > 0 ? Math.Min(1.0, width / 2000.0) : 1.0;
        return baseSag * factor * widthFactor;
    }

    /// <summary>
    /// 给出绳上任意 x 处的下垂量。抛物线：两端(0) 到 中心(maxSagAtCenter)。
    /// 归一化 t ∈ [0,1]，sag = max * 4t(1-t)。
    /// </summary>
    public static double SagAt(double centerX, double maxSagAtCenter, double width, double x)
    {
        if (width <= 0) return 0;
        // 抛物线：两端(0) 到 中心(maxSag) 。归一化 t ∈ [0,1]，sag = max * 4t(1-t)。
        var t = (x - (centerX - width / 2)) / width;   // 相对绳带左端归一化
        t = Math.Clamp(t, 0.0, 1.0);
        return maxSagAtCenter * 4 * t * (1 - t);
    }
}
namespace LenovoFanGuard.Core.Control;

/// <summary>托盘温度分档：绿 &lt;65°C / 黄 65–79°C / 红 ≥80°C，无有效读数归 Unknown。</summary>
public enum TemperatureBand
{
    /// <summary>无有效读数（null、NaN 或无穷大），托盘显示灰色。</summary>
    Unknown = 0,

    /// <summary>正常（&lt;65°C），绿色。</summary>
    Normal = 1,

    /// <summary>偏热（65–79°C），黄色。</summary>
    Warm = 2,

    /// <summary>高温（≥80°C），红色。</summary>
    Hot = 3,
}

/// <summary>
/// 托盘温度分档分类器（纯逻辑）：托盘刷新桶与图标颜色共用同一阈值，避免两套副本漂移。
/// 阈值对齐验收：绿 &lt;65 / 黄 65–79 / 红 ≥80。
/// </summary>
public static class TemperatureBandClassifier
{
    /// <summary>黄色档起始温度（°C，含）。</summary>
    public const double WarmThresholdCelsius = 65;

    /// <summary>红色档起始温度（°C，含）。</summary>
    public const double HotThresholdCelsius = 80;

    /// <summary>
    /// 把有效温度（°C）分档；null、NaN、±Infinity 视为无有效读数返回
    /// <see cref="TemperatureBand.Unknown"/>。
    /// </summary>
    public static TemperatureBand Classify(double? celsius)
    {
        if (celsius is not { } value || double.IsNaN(value) || double.IsInfinity(value))
        {
            return TemperatureBand.Unknown;
        }

        if (value < WarmThresholdCelsius)
        {
            return TemperatureBand.Normal;
        }

        return value < HotThresholdCelsius ? TemperatureBand.Warm : TemperatureBand.Hot;
    }
}

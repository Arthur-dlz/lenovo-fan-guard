namespace LenovoFanGuard.Core.Control;

/// <summary>
/// 温控配置清洗：维修级兜底，保证从配置文件或仪表盘流入的非法值不会进入策略状态机。
/// 规则（与原有 TrayApplicationContext 私有实现等价）：非法 Mode 回 Auto；越界回默认值；
/// Low 不低于 High；每档范围与默认值以本类公开常量为唯一来源，控件范围/提示文案共用。
/// </summary>
public static class ThermalPolicyConfigSanitizer
{
    /// <summary>高温触发阈值下限（°C）。</summary>
    public const int MinHighThresholdCelsius = 75;

    /// <summary>高温触发阈值上限（°C）。</summary>
    public const int MaxHighThresholdCelsius = 80;

    /// <summary>高温触发阈值默认值（°C）。</summary>
    public const int DefaultHighThresholdCelsius = 75;

    /// <summary>低温回落阈值下限（°C）。</summary>
    public const int MinLowThresholdCelsius = 60;

    /// <summary>低温回落阈值上限（°C）。</summary>
    public const int MaxLowThresholdCelsius = 65;

    /// <summary>低温回落阈值默认值（°C）。</summary>
    public const int DefaultLowThresholdCelsius = 60;

    /// <summary>迟滞秒数下限。</summary>
    public const int MinDwellSeconds = 1;

    /// <summary>迟滞秒数上限。</summary>
    public const int MaxDwellSeconds = 60;

    /// <summary>高温迟滞默认值（秒）。</summary>
    public const int DefaultHighDwellSeconds = 3;

    /// <summary>低温迟滞默认值（秒）。</summary>
    public const int DefaultLowDwellSeconds = 5;

    /// <summary>CPU 占用阈值下限（%）。</summary>
    public const int MinCpuThresholdPercent = 1;

    /// <summary>CPU 占用阈值上限（%）。</summary>
    public const int MaxCpuThresholdPercent = 100;

    /// <summary>CPU 占用阈值默认值（%）。</summary>
    public const int DefaultCpuThresholdPercent = 85;

    /// <summary>手动强冷安全超时下限。</summary>
    public static readonly TimeSpan MinForceMaxTimeout = TimeSpan.FromHours(2);

    /// <summary>手动强冷安全超时上限。</summary>
    public static readonly TimeSpan MaxForceMaxTimeout = TimeSpan.FromHours(4);

    /// <summary>手动强冷安全超时默认值（3h）。</summary>
    public static readonly TimeSpan DefaultForceMaxTimeout = TimeSpan.FromHours(3);

    /// <summary>
    /// 就地清洗配置：非法枚举回默认模式，越界数值回默认值，Low 不低于 High。
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="config"/> 为 null。</exception>
    public static void Sanitize(ThermalPolicyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (!Enum.IsDefined(typeof(ThermalMode), config.Mode))
        {
            config.Mode = ThermalMode.Auto;
        }

        if (config.HighThresholdCelsius is < MinHighThresholdCelsius or > MaxHighThresholdCelsius)
        {
            config.HighThresholdCelsius = DefaultHighThresholdCelsius;
        }

        if (config.LowThresholdCelsius is < MinLowThresholdCelsius or > MaxLowThresholdCelsius)
        {
            config.LowThresholdCelsius = DefaultLowThresholdCelsius;
        }

        if (config.LowThresholdCelsius >= config.HighThresholdCelsius)
        {
            config.LowThresholdCelsius = config.HighThresholdCelsius - 1;
        }

        if (config.HighDwellSeconds is < MinDwellSeconds or > MaxDwellSeconds)
        {
            config.HighDwellSeconds = DefaultHighDwellSeconds;
        }

        if (config.LowDwellSeconds is < MinDwellSeconds or > MaxDwellSeconds)
        {
            config.LowDwellSeconds = DefaultLowDwellSeconds;
        }

        if (config.ForceMaxTimeout < MinForceMaxTimeout || config.ForceMaxTimeout > MaxForceMaxTimeout)
        {
            config.ForceMaxTimeout = DefaultForceMaxTimeout;
        }

        if (config.CpuUsageThresholdPercent is < MinCpuThresholdPercent or > MaxCpuThresholdPercent)
        {
            config.CpuUsageThresholdPercent = DefaultCpuThresholdPercent;
        }
    }
}

using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Telemetry;

namespace LenovoFanGuard.Core.Control;

/// <summary>
/// Auto 模式温控策略（纯逻辑，逻辑下沉 Core 以便单测）：
/// 有效温度取 Package/MaxCore 最大值；≥高温阈值累计 high dwell，达阈值且当前非强冷时切强冷；
/// ≤低温阈值累计 low dwell，达阈值且当前强冷时回落 DYTC 性能档；中间区与无信号清零迟滞。
/// 温度缺失时按 GetSystemTimes CPU 占用率与 <see cref="ThermalPolicyConfig.CpuUsageThresholdPercent"/>
/// 分高/低（补充约束 §3 无管理员降级）。本类不写配置、不碰 IO、不含定时器。
/// </summary>
public sealed class AutoThermalPolicy
{
    private readonly ThermalPolicyConfig _config;
    private double _highDwellSeconds;
    private double _lowDwellSeconds;

    public AutoThermalPolicy(ThermalPolicyConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    /// <summary>
    /// 用一次快照与距上次评估的秒数推进策略，返回需要切换的档位；不需要切换返回 null。
    /// elapsed 非正（首帧/时钟回退）直接返回 null 且不累计。
    /// </summary>
    public FanLevel? Evaluate(TelemetrySnapshot snapshot, FanLevel currentLevel, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (elapsedSeconds <= 0)
        {
            return null;
        }

        switch (Classify(snapshot))
        {
            case ThermalSignal.High:
                _lowDwellSeconds = 0;
                _highDwellSeconds += elapsedSeconds;
                if (_highDwellSeconds >= _config.HighDwellSeconds && currentLevel != FanLevel.MaxCooling)
                {
                    _highDwellSeconds = 0;
                    return FanLevel.MaxCooling;
                }

                return null;

            case ThermalSignal.Low:
                _highDwellSeconds = 0;
                _lowDwellSeconds += elapsedSeconds;
                if (_lowDwellSeconds >= _config.LowDwellSeconds && currentLevel == FanLevel.MaxCooling)
                {
                    _lowDwellSeconds = 0;
                    return FanLevel.DytcPerformance;
                }

                return null;

            default:
                // 中间区或完全没有可用信号：迟滞清零，保持当前档位。
                Reset();
                return null;
        }
    }

    /// <summary>清零高/低温累计（模式切换、ForceMax 起止、传感器恢复时由调用方显式重置）。</summary>
    public void Reset()
    {
        _highDwellSeconds = 0;
        _lowDwellSeconds = 0;
    }

    private ThermalSignal Classify(TelemetrySnapshot snapshot)
    {
        var temperature = EffectiveTemperature(snapshot);
        if (temperature is { } celsius)
        {
            if (celsius >= _config.HighThresholdCelsius)
            {
                return ThermalSignal.High;
            }

            return celsius <= _config.LowThresholdCelsius ? ThermalSignal.Low : ThermalSignal.Neutral;
        }

        // 无温度（LHM 不可用）：用 GetSystemTimes 占用率兜底，占用低视同低温。
        if (snapshot.CpuUsagePercent is not { } usage)
        {
            return ThermalSignal.Neutral;
        }

        return usage >= _config.CpuUsageThresholdPercent ? ThermalSignal.High : ThermalSignal.Low;
    }

    private static double? EffectiveTemperature(TelemetrySnapshot snapshot)
    {
        var package = snapshot.CpuPackageTemperatureCelsius;
        var maxCore = snapshot.MaxCoreTemperatureCelsius;
        if (package is null)
        {
            return maxCore;
        }

        if (maxCore is null)
        {
            return package;
        }

        return Math.Max(package.Value, maxCore.Value);
    }

    private enum ThermalSignal
    {
        Neutral,
        High,
        Low,
    }
}

using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Control;

/// <summary>
/// AutoThermalPolicy 契约：高温/低温迟滞（默认 75/60°C、3/5s）、中间区重置、
/// 温度缺失时按 CPU 占用阈值兜底、Reset 与 elapsed 边界。纯逻辑，不碰硬件。
/// </summary>
public sealed class AutoThermalPolicyTests
{
    private static TelemetrySnapshot Snapshot(double? package = null, double? maxCore = null, double? usage = null)
        => new(package, maxCore, null, usage, false, TelemetrySource.LibreHardwareMonitor);

    private static TelemetrySnapshot Hot() => Snapshot(package: 80.0);

    private static TelemetrySnapshot Cold() => Snapshot(package: 55.0);

    private static TelemetrySnapshot Middle() => Snapshot(package: 70.0);

    private static AutoThermalPolicy NewPolicy() => new(new ThermalPolicyConfig());

    [Fact]
    public void Evaluate_HighTemperatureUnder3Seconds_ReturnsNull()
    {
        var policy = NewPolicy();

        Assert.Null(policy.Evaluate(Hot(), FanLevel.DytcPerformance, 2.9));
    }

    [Fact]
    public void Evaluate_HighTemperatureAt3Seconds_ReturnsMaxCooling()
    {
        var policy = NewPolicy();
        policy.Evaluate(Hot(), FanLevel.DytcPerformance, 2.9);

        Assert.Equal(FanLevel.MaxCooling, policy.Evaluate(Hot(), FanLevel.DytcPerformance, 0.1));
    }

    [Fact]
    public void Evaluate_AlreadyMaxCooling_DoesNotRequestMaxAgain()
    {
        var policy = NewPolicy();

        Assert.Null(policy.Evaluate(Hot(), FanLevel.MaxCooling, 4.0));
    }

    [Fact]
    public void Evaluate_MaxCoolingLowTemperatureUnder5Seconds_ReturnsNull()
    {
        var policy = NewPolicy();

        Assert.Null(policy.Evaluate(Cold(), FanLevel.MaxCooling, 4.9));
    }

    [Fact]
    public void Evaluate_MaxCoolingLowTemperatureAt5Seconds_ReturnsDytcPerformance()
    {
        var policy = NewPolicy();
        policy.Evaluate(Cold(), FanLevel.MaxCooling, 4.9);

        Assert.Equal(FanLevel.DytcPerformance, policy.Evaluate(Cold(), FanLevel.MaxCooling, 0.1));
    }

    [Fact]
    public void Evaluate_DytcPerformanceWithLowTemperature_ReturnsNull()
    {
        var policy = NewPolicy();

        Assert.Null(policy.Evaluate(Cold(), FanLevel.DytcPerformance, 10.0));
    }

    [Fact]
    public void Evaluate_MiddleTemperature_ResetsAccumulatedHighDwell()
    {
        var policy = NewPolicy();
        policy.Evaluate(Hot(), FanLevel.DytcPerformance, 2.9);
        policy.Evaluate(Middle(), FanLevel.DytcPerformance, 1.0);

        Assert.Null(policy.Evaluate(Hot(), FanLevel.DytcPerformance, 1.0));
    }

    [Fact]
    public void Evaluate_NoTemperatureButHighCpuUsage_UsesHighDwellThenMax()
    {
        var policy = NewPolicy();
        var noTemperature = Snapshot(usage: 95.0);

        Assert.Null(policy.Evaluate(noTemperature, FanLevel.DytcPerformance, 2.9));
        Assert.Equal(FanLevel.MaxCooling, policy.Evaluate(noTemperature, FanLevel.DytcPerformance, 0.1));
    }

    [Fact]
    public void Evaluate_MaxCoolingNoTemperatureLowCpuUsage_UsesLowDwellThenDytc()
    {
        var policy = NewPolicy();
        var noTemperature = Snapshot(usage: 20.0);

        Assert.Null(policy.Evaluate(noTemperature, FanLevel.MaxCooling, 4.9));
        Assert.Equal(FanLevel.DytcPerformance, policy.Evaluate(noTemperature, FanLevel.MaxCooling, 0.1));
    }

    [Fact]
    public void Evaluate_NoTemperatureAndNoCpuUsage_ReturnsNullAndResetsDwell()
    {
        var policy = NewPolicy();
        policy.Evaluate(Hot(), FanLevel.DytcPerformance, 2.9);

        Assert.Null(policy.Evaluate(Snapshot(), FanLevel.DytcPerformance, 1.0));
        Assert.Null(policy.Evaluate(Hot(), FanLevel.DytcPerformance, 1.0));
    }

    [Fact]
    public void Reset_ClearsAccumulatedDwell()
    {
        var policy = NewPolicy();
        policy.Evaluate(Hot(), FanLevel.DytcPerformance, 2.9);

        policy.Reset();

        Assert.Null(policy.Evaluate(Hot(), FanLevel.DytcPerformance, 0.5));
    }

    [Fact]
    public void Evaluate_NonPositiveElapsed_DoesNotAccumulate()
    {
        var policy = NewPolicy();

        Assert.Null(policy.Evaluate(Hot(), FanLevel.DytcPerformance, 0.0));
        Assert.Null(policy.Evaluate(Hot(), FanLevel.DytcPerformance, -1.0));
        Assert.Null(policy.Evaluate(Hot(), FanLevel.DytcPerformance, 2.9));
    }
}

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

    [Theory]
    [InlineData(70.0, 95.0)]
    [InlineData(80.0, 60.0)]
    [InlineData(null, 90.0)]
    public void Evaluate_EffectiveTemperature_UsesMaxOfPackageAndMaxCore(double? package, double? maxCore)
    {
        // 有效温度取 Package/MaxCore 最大值；退化成只看 package 时前两例会漏判，
        // maxCore 单路为 null 组合时第三例会直接失效。
        var policy = NewPolicy();

        Assert.Equal(
            FanLevel.MaxCooling,
            policy.Evaluate(Snapshot(package: package, maxCore: maxCore), FanLevel.DytcPerformance, 3.0));
    }

    [Fact]
    public void Evaluate_NonFinitePackageWithValidMaxCore_StillTriggersMaxCooling()
    {
        var policy = NewPolicy();

        // Package 是 NaN、MaxCore 有效 90：旧实现 Math.Max(NaN, 90)=NaN → 中性，静默不升档；
        // 有效温度必须过滤非有限值后取到 90。
        Assert.Equal(
            FanLevel.MaxCooling,
            policy.Evaluate(
                Snapshot(package: double.NaN, maxCore: 90.0),
                FanLevel.DytcPerformance,
                3.0));
    }

    [Fact]
    public void Evaluate_NonFiniteTemperaturesWithHighCpuUsage_UsesHighDwellThenMax()
    {
        var policy = NewPolicy();
        var unusableTemperature = Snapshot(
            package: double.NaN,
            maxCore: double.PositiveInfinity,
            usage: 95.0);

        // 全无效 = 温度不可用 → 走既有占用率兜底（补充约束 §3），高占用累计 3s 切强冷。
        Assert.Null(policy.Evaluate(unusableTemperature, FanLevel.DytcPerformance, 2.9));
        Assert.Equal(
            FanLevel.MaxCooling,
            policy.Evaluate(unusableTemperature, FanLevel.DytcPerformance, 0.1));
    }

    [Fact]
    public void Evaluate_NonFiniteTemperaturesWithoutCpuUsage_ReturnsNull()
    {
        var policy = NewPolicy();
        var unusableTemperature = Snapshot(
            package: double.NaN,
            maxCore: double.PositiveInfinity);

        // 全无效且无占用率兜底信号：温度不可用 → Neutral，不乱升档。
        Assert.Null(policy.Evaluate(unusableTemperature, FanLevel.DytcPerformance, 10.0));
    }

    [Fact]
    public void Evaluate_TemperatureExactlyAtHighThreshold_TriggersMax()
    {
        var policy = NewPolicy();

        Assert.Equal(FanLevel.MaxCooling, policy.Evaluate(Snapshot(package: 75.0), FanLevel.DytcPerformance, 3.0));
    }

    [Fact]
    public void Evaluate_TemperatureExactlyAtLowThreshold_FromMax_TriggersDytc()
    {
        var policy = NewPolicy();

        Assert.Equal(FanLevel.DytcPerformance, policy.Evaluate(Snapshot(package: 60.0), FanLevel.MaxCooling, 5.0));
    }

    [Fact]
    public void Evaluate_JustBelowHighThreshold_FromDytc_DoesNotTrigger()
    {
        var policy = NewPolicy();

        Assert.Null(policy.Evaluate(Snapshot(package: 74.9), FanLevel.DytcPerformance, 10.0));
    }

    [Fact]
    public void Evaluate_JustAboveLowThreshold_FromMax_DoesNotTrigger()
    {
        var policy = NewPolicy();

        Assert.Null(policy.Evaluate(Snapshot(package: 60.1), FanLevel.MaxCooling, 10.0));
    }

    [Fact]
    public void Evaluate_CpuUsageExactlyAtThreshold_WithoutTemperature_TriggersMax()
    {
        // 用非默认阈值锚定配置字段读取：默认 85% 时实现硬编码 85 也能全绿。
        var policy = new AutoThermalPolicy(new ThermalPolicyConfig
        {
            HighThresholdCelsius = 78,
            HighDwellSeconds = 1,
            CpuUsageThresholdPercent = 70,
        });

        Assert.Equal(FanLevel.MaxCooling, policy.Evaluate(Snapshot(usage: 70.0), FanLevel.DytcPerformance, 3.0));
    }

    [Fact]
    public void Evaluate_CpuUsageJustBelowThreshold_WithoutTemperature_DoesNotTrigger()
    {
        var policy = new AutoThermalPolicy(new ThermalPolicyConfig
        {
            HighThresholdCelsius = 78,
            HighDwellSeconds = 1,
            CpuUsageThresholdPercent = 70,
        });

        Assert.Null(policy.Evaluate(Snapshot(usage: 69.9), FanLevel.DytcPerformance, 10.0));
    }

    [Fact]
    public void Evaluate_CustomThresholdAndHighDwell_AreHonored()
    {
        var policy = new AutoThermalPolicy(new ThermalPolicyConfig
        {
            HighThresholdCelsius = 78,
            HighDwellSeconds = 1,
        });

        // 77.9 低于自定义高温阈值：即便持续 2s 也不能触发（硬编码 75 会在此处提前切强冷）。
        Assert.Null(policy.Evaluate(Snapshot(package: 77.9), FanLevel.DytcPerformance, 2.0));

        // 78.0 且迟滞只有 1s：硬编码 3s 或误读 LowDwellSeconds(5s) 都会错过。
        Assert.Equal(FanLevel.MaxCooling, policy.Evaluate(Snapshot(package: 78.0), FanLevel.DytcPerformance, 1.0));
    }

    [Fact]
    public void Evaluate_CustomLowThresholdAndLowDwell_AreHonored()
    {
        var policy = new AutoThermalPolicy(new ThermalPolicyConfig
        {
            LowThresholdCelsius = 65,
            LowDwellSeconds = 1,
        });

        // 65.1 高于自定义低温阈值：即便持续 10s 也不能回落（硬编码 60 会在此处提前回落）。
        Assert.Null(policy.Evaluate(Snapshot(package: 65.1), FanLevel.MaxCooling, 10.0));

        // 64.9 且低温迟滞只有 1s：硬编码 5s 或误读 HighDwellSeconds(3s) 都会错过。
        Assert.Equal(FanLevel.DytcPerformance, policy.Evaluate(Snapshot(package: 64.9), FanLevel.MaxCooling, 1.0));
    }

    [Fact]
    public void Evaluate_TemperatureOscillatingAcrossThresholds_DoesNotFlap()
    {
        var policy = NewPolicy();

        // 高温阈值上下 0.1°C 反复穿越：中间区清零迟滞，始终不触发强冷。
        for (var i = 0; i < 10; i++)
        {
            Assert.Null(policy.Evaluate(Snapshot(package: 75.1), FanLevel.DytcPerformance, 1.0));
            Assert.Null(policy.Evaluate(Snapshot(package: 74.9), FanLevel.DytcPerformance, 1.0));
        }

        // 低温阈值上下 0.1°C 反复穿越：同样不触发回落（低频信号被中间区清零）。
        for (var i = 0; i < 10; i++)
        {
            Assert.Null(policy.Evaluate(Snapshot(package: 59.9), FanLevel.MaxCooling, 1.0));
            Assert.Null(policy.Evaluate(Snapshot(package: 60.1), FanLevel.MaxCooling, 1.0));
        }
    }
}

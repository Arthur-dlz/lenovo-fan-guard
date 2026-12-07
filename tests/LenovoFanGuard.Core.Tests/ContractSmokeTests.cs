using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Power;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// t0 契约冒烟：只验证接口/类型契约与默认值对齐《实机实测补充约束》，不触及硬件。
/// </summary>
public class ContractSmokeTests
{
    [Fact]
    public void ThermalPolicyConfig_DefaultsMatchFieldConstraints()
    {
        var cfg = new ThermalPolicyConfig();

        Assert.Equal(ThermalMode.Auto, cfg.Mode);
        Assert.Equal(75, cfg.HighThresholdCelsius);
        Assert.Equal(60, cfg.LowThresholdCelsius);
        Assert.Equal(3, cfg.HighDwellSeconds);
        Assert.Equal(5, cfg.LowDwellSeconds);
        Assert.Equal(TimeSpan.FromHours(3), cfg.ForceMaxTimeout);
    }

    [Fact]
    public void FanLevel_HasThreeTiers()
    {
        var levels = Enum.GetValues<FanLevel>();

        Assert.Equal(3, levels.Length);
        Assert.Contains(FanLevel.EcAuto, levels);
        Assert.Contains(FanLevel.DytcPerformance, levels);
        Assert.Contains(FanLevel.MaxCooling, levels);
    }

    [Fact]
    public void TelemetrySnapshot_CarriesBlueprintFields()
    {
        var snap = new TelemetrySnapshot(
            CpuPackageTemperatureCelsius: 62.0,
            MaxCoreTemperatureCelsius: 68.0,
            PackagePowerWatts: 35.5,
            CpuUsagePercent: 42.0,
            IsThermalThrottling: false,
            Source: TelemetrySource.LibreHardwareMonitor);

        Assert.Equal(62.0, snap.CpuPackageTemperatureCelsius);
        Assert.Equal(68.0, snap.MaxCoreTemperatureCelsius);
        Assert.Equal(35.5, snap.PackagePowerWatts);
        Assert.Equal(42.0, snap.CpuUsagePercent);
        Assert.False(snap.IsThermalThrottling);
        Assert.Equal(TelemetrySource.LibreHardwareMonitor, snap.Source);
    }

    [Fact]
    public void ContractInterfaces_Exist()
    {
        // 编译期/反射检查：六个契约中在 Core 层的四个接口与两个类型均可引用。
        Assert.NotNull(typeof(IFanController));
        Assert.NotNull(typeof(IEnergyDrvTransport));
        Assert.NotNull(typeof(ITelemetryProvider));
        Assert.NotNull(typeof(ISleepGuard));
        Assert.NotNull(typeof(TelemetrySnapshot));
        Assert.NotNull(typeof(ThermalPolicyConfig));
    }
}

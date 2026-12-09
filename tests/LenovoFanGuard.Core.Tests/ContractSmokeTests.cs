using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Power;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// 骨架契约冒烟：只验证接口/类型契约与默认值对齐《实机实测补充约束》，不触及硬件。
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
        Assert.Equal(85, cfg.CpuUsageThresholdPercent);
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
    public void EnergyDrvProtocol_ExposesMeasuredConstants()
    {
        Assert.Equal(0x831020C0u, EnergyDrvProtocol.MaxCoolingWriteIoctl);
        Assert.Equal(0x831020C4u, EnergyDrvProtocol.MaxCoolingReadIoctl);
        Assert.Equal(133u, EnergyDrvProtocol.MaxCoolingStateNormal);
        Assert.Equal(3u, EnergyDrvProtocol.MaxCoolingStateFast);
        Assert.Equal(0x8310213Cu, EnergyDrvProtocol.DytcIoctl);
        Assert.Equal(0x0012B001u, EnergyDrvProtocol.DytcPerformanceSetRequest);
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

        // DYTC 初始档回写必须有显式入口（退出/异常兜底）。
        var tryGet = typeof(IEnergyDrvTransport).GetMethod(
            nameof(IEnergyDrvTransport.TryGetDytcPerformance),
            new[] { typeof(uint).MakeByRefType() });
        Assert.NotNull(tryGet);
        Assert.Equal(typeof(bool), tryGet!.ReturnType);
        Assert.True(tryGet.GetParameters()[0].IsOut);

        // 回写参数用 uint? 表达「可能没有初始档」，编译器无法约束的 bool 门禁不再需要。
        var restore = typeof(IEnergyDrvTransport).GetMethod(
            nameof(IEnergyDrvTransport.RestoreDytcPerformance),
            new[] { typeof(uint?) });
        Assert.NotNull(restore);
        Assert.Equal(typeof(bool), restore!.ReturnType);
        Assert.Equal(typeof(uint), Nullable.GetUnderlyingType(restore.GetParameters()[0].ParameterType));

        // 三条写路径都必须有失败通道（返回 bool），不得退回 void 静默吞失败。
        foreach (var writeName in new[]
        {
            nameof(IEnergyDrvTransport.WriteMaxCooling),
            nameof(IEnergyDrvTransport.SetDytcPerformance),
            nameof(IEnergyDrvTransport.RestoreDytcPerformance),
        })
        {
            var write = typeof(IEnergyDrvTransport).GetMethod(writeName);
            Assert.NotNull(write);
            Assert.Equal(typeof(bool), write!.ReturnType);
        }

        // 旧成员：无成功/失败语义的读取与无参回写一律移除。
        Assert.Null(typeof(IEnergyDrvTransport).GetMethod("GetDytcPerformance"));
        Assert.Null(typeof(IEnergyDrvTransport).GetMethod("ResetDytcPerformance"));
    }
}

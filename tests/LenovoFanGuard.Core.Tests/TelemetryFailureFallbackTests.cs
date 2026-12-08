using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Hardware;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Control;

/// <summary>
/// 传感器连续失败「是否回落」判据契约（从 TrayApplicationContext 下沉）：
/// ForceMax 任意档、或 Auto 正处于强冷时必须回落；Auto 已在 DYTC/EC 或 Normal 模式不重复切换。
/// 档位写入、托盘文案与持久化仍留在 App。
/// </summary>
public sealed class TelemetryFailureFallbackTests
{
    [Theory]
    [InlineData(ThermalMode.ForceMax, FanLevel.EcAuto, true)]
    [InlineData(ThermalMode.ForceMax, FanLevel.MaxCooling, true)]
    [InlineData(ThermalMode.Auto, FanLevel.MaxCooling, true)]
    [InlineData(ThermalMode.Auto, FanLevel.DytcPerformance, false)]
    [InlineData(ThermalMode.Auto, FanLevel.EcAuto, false)]
    [InlineData(ThermalMode.Normal, FanLevel.MaxCooling, false)]
    public void ShouldFallBack_OnlyForManualForceMaxOrAutoMaxCooling(
        ThermalMode mode,
        FanLevel currentLevel,
        bool expected)
    {
        Assert.Equal(expected, TelemetryFailureFallback.ShouldFallBack(mode, currentLevel));
    }
}

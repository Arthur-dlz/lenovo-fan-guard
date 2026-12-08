using LenovoFanGuard.Core.Control;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Control;

/// <summary>
/// 阈值清洗契约（从 TrayApplicationContext 私有 Sanitize 下沉）：
/// 非法枚举回 Auto、越界回默认、2–4h 边界保留、合法配置不被改写、null 明确拒绝。
/// 锁住仪表盘“界面值 = 生效值”所依赖的钳制/默认值语义。
/// </summary>
public sealed class ThermalPolicyConfigSanitizerTests
{
    [Theory]
    [InlineData(99)]
    [InlineData(-1)]
    public void Sanitize_InvalidMode_FallsBackToAuto(int raw)
    {
        var config = new ThermalPolicyConfig { Mode = (ThermalMode)raw };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(ThermalMode.Auto, config.Mode);
    }

    [Theory]
    [InlineData(74)]
    [InlineData(81)]
    public void Sanitize_OutOfRangeHighThreshold_FallsBackToDefault(int value)
    {
        var config = new ThermalPolicyConfig { HighThresholdCelsius = value };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(75, config.HighThresholdCelsius);
    }

    [Theory]
    [InlineData(59)]
    [InlineData(66)]
    public void Sanitize_OutOfRangeLowThreshold_FallsBackToDefault(int value)
    {
        var config = new ThermalPolicyConfig { LowThresholdCelsius = value };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(60, config.LowThresholdCelsius);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61)]
    public void Sanitize_OutOfRangeHighDwell_FallsBackToDefault(int value)
    {
        var config = new ThermalPolicyConfig { HighDwellSeconds = value };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(3, config.HighDwellSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(61)]
    public void Sanitize_OutOfRangeLowDwell_FallsBackToDefault(int value)
    {
        var config = new ThermalPolicyConfig { LowDwellSeconds = value };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(5, config.LowDwellSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public void Sanitize_OutOfRangeCpuThreshold_FallsBackToDefault(int value)
    {
        var config = new ThermalPolicyConfig { CpuUsageThresholdPercent = value };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(85, config.CpuUsageThresholdPercent);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Sanitize_OutOfRangeForceMaxTimeout_FallsBackToThreeHours(int hours)
    {
        var config = new ThermalPolicyConfig { ForceMaxTimeout = TimeSpan.FromHours(hours) };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(TimeSpan.FromHours(3), config.ForceMaxTimeout);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Sanitize_ForceMaxTimeoutBoundaries_ArePreserved(int hours)
    {
        var config = new ThermalPolicyConfig { ForceMaxTimeout = TimeSpan.FromHours(hours) };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(TimeSpan.FromHours(hours), config.ForceMaxTimeout);
    }

    [Fact]
    public void Sanitize_FullyValidConfig_IsUnchanged()
    {
        var config = new ThermalPolicyConfig
        {
            Mode = ThermalMode.Normal,
            HighThresholdCelsius = 80,
            LowThresholdCelsius = 65,
            HighDwellSeconds = 60,
            LowDwellSeconds = 1,
            ForceMaxTimeout = TimeSpan.FromHours(4),
            CpuUsageThresholdPercent = 100,
            SleepGuardEnabled = true,
            BlackoutScreenEnabled = true,
        };

        ThermalPolicyConfigSanitizer.Sanitize(config);

        Assert.Equal(ThermalMode.Normal, config.Mode);
        Assert.Equal(80, config.HighThresholdCelsius);
        Assert.Equal(65, config.LowThresholdCelsius);
        Assert.Equal(60, config.HighDwellSeconds);
        Assert.Equal(1, config.LowDwellSeconds);
        Assert.Equal(TimeSpan.FromHours(4), config.ForceMaxTimeout);
        Assert.Equal(100, config.CpuUsageThresholdPercent);
        Assert.True(config.SleepGuardEnabled);
        Assert.True(config.BlackoutScreenEnabled);
    }

    [Fact]
    public void Sanitize_Null_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() =>
        {
            ThermalPolicyConfigSanitizer.Sanitize(null!);
        });
    }
}

using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// TelemetrySnapshot.EffectiveTemperatureCelsius 契约：过滤 NaN/±∞ 后取 Package/MaxCore 最大者；
/// 全无效返回 null，表示「温度不可用」，调用方走既有占用率兜底或中性，不把 NaN 当有效读数。
/// </summary>
public sealed class TelemetrySnapshotTests
{
    private static TelemetrySnapshot Snapshot(double? package, double? maxCore)
        => new(package, maxCore, null, null, false, TelemetrySource.LibreHardwareMonitor);

    [Fact]
    public void EffectiveTemperature_OnlyPackage_ReturnsPackage()
    {
        Assert.Equal(62.0, Snapshot(62.0, null).EffectiveTemperatureCelsius);
    }

    [Fact]
    public void EffectiveTemperature_OnlyMaxCore_ReturnsMaxCore()
    {
        Assert.Equal(68.0, Snapshot(null, 68.0).EffectiveTemperatureCelsius);
    }

    [Fact]
    public void EffectiveTemperature_BothValid_ReturnsMax()
    {
        Assert.Equal(68.0, Snapshot(62.0, 68.0).EffectiveTemperatureCelsius);
    }

    [Fact]
    public void EffectiveTemperature_PackageNaN_UsesValidMaxCore()
    {
        // 旧实现 Math.Max(NaN, 70)=NaN 会把整条链路拖成「有效但中性」，这里必须取到 70。
        Assert.Equal(70.0, Snapshot(double.NaN, 70.0).EffectiveTemperatureCelsius);
    }

    [Fact]
    public void EffectiveTemperature_MaxCorePositiveInfinity_UsesValidPackage()
    {
        Assert.Equal(62.0, Snapshot(62.0, double.PositiveInfinity).EffectiveTemperatureCelsius);
    }

    [Theory]
    [InlineData(double.NaN, null)]
    [InlineData(null, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, double.NaN)]
    [InlineData(null, null)]
    public void EffectiveTemperature_AllInvalid_ReturnsNull(double? package, double? maxCore)
    {
        // 全无效 = 温度不可用：返回 null 交给调用方走占用率兜底/中性，不冒充有效读数。
        Assert.Null(Snapshot(package, maxCore).EffectiveTemperatureCelsius);
    }
}

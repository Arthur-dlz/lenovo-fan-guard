using LenovoFanGuard.Core.Control;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Control;

/// <summary>
/// 托盘温度分档契约：绿 &lt;65°C / 黄 65–79°C / 红 ≥80°C，null 与 NaN/±∞ 归 Unknown。
/// 纯逻辑，供托盘刷新桶与图标颜色共用，消除两套阈值副本。
/// </summary>
public sealed class TemperatureBandClassifierTests
{
    [Theory]
    [InlineData(0.0, TemperatureBand.Normal)]
    [InlineData(64.9, TemperatureBand.Normal)]
    [InlineData(65.0, TemperatureBand.Warm)]
    [InlineData(79.9, TemperatureBand.Warm)]
    [InlineData(80.0, TemperatureBand.Hot)]
    [InlineData(100.0, TemperatureBand.Hot)]
    public void Classify_MapsThresholdBoundaries(double celsius, TemperatureBand expected)
    {
        Assert.Equal(expected, TemperatureBandClassifier.Classify(celsius));
    }

    [Fact]
    public void Classify_Null_ReturnsUnknown()
    {
        Assert.Equal(TemperatureBand.Unknown, TemperatureBandClassifier.Classify(null));
    }

    [Fact]
    public void Classify_NonFiniteValues_ReturnUnknown()
    {
        // 传感器垃圾值（NaN/±∞）不得落入红色档，按“无有效读数”处理。
        Assert.Equal(TemperatureBand.Unknown, TemperatureBandClassifier.Classify(double.NaN));
        Assert.Equal(TemperatureBand.Unknown, TemperatureBandClassifier.Classify(double.PositiveInfinity));
        Assert.Equal(TemperatureBand.Unknown, TemperatureBandClassifier.Classify(double.NegativeInfinity));
    }

    [Fact]
    public void ThresholdConstants_MatchAcceptanceCriteria()
    {
        Assert.Equal(65d, TemperatureBandClassifier.WarmThresholdCelsius);
        Assert.Equal(80d, TemperatureBandClassifier.HotThresholdCelsius);
    }
}

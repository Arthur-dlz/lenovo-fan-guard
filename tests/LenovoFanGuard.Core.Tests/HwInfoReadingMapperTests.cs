using System.Text;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// HWiNFO 语义映射契约（纯函数）：Temp/Power/Usage/Throttling 标签映射、缺失留 null 禁瞎映射、
/// NaN/±∞ 同 EffectiveTemperatureCelsius 口径过滤、LabelUser 空回落 LabelOrig、
/// 中文标签多编码形态（UTF-8/GBK 解码残留）可命中。
/// </summary>
public sealed class HwInfoReadingMapperTests
{
    private static HwInfoReadingElement Reading(
        HwInfoReadingType type, string labelOrig, string labelUser, double value,
        string unit = "")
        => new(type, 0, 1, labelOrig, labelUser, unit, value, value, value, value);

    /// <summary>模拟解析器 Latin1 口径下 HWiNFO 写 UTF-8 中文标签的解码残留。</summary>
    private static string Utf8Mojibake(string text)
        => Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(text));

    /// <summary>模拟解析器 Latin1 口径下 HWiNFO 写 GBK 中文标签的解码残留。</summary>
    private static string GbkMojibake(params byte[] gbkBytes)
        => Encoding.Latin1.GetString(gbkBytes);

    /// <summary>默认 CPU 传感器上下文（NameUser 空走 NameOrig，覆盖回落口径）。</summary>
    private static readonly HwInfoSensorElement[] CpuSensors =
        { new(11, 0, "CPU [#0]: Intel Core", string.Empty) };

    [Fact]
    public void TryMap_NonCpuSensorReadings_AreExcluded()
    {
        // 只映射 CPU 传感器名下读数（评审必修）：非 CPU「…Package」先到先得会锁低温漏触发。
        var sensors = new[]
        {
            new HwInfoSensorElement(21, 0, "GPU [#0]: NVIDIA GeForce", "GPU"),
            new HwInfoSensorElement(11, 0, "CPU [#0]: Intel Core", "CPU"),
        };
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "GPU Package", "GPU Package", 30.0) with { SensorIndex = 0 },
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 55.0) with { SensorIndex = 1 },
        };

        var snapshot = HwInfoReadingMapper.TryMap(sensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(55.0, snapshot!.CpuPackageTemperatureCelsius);
    }

    [Fact]
    public void TryMap_OutOfRangeSensorIndex_IsSkipped()
    {
        // SensorIndex 越界（损坏数据）保守丢弃：宁可漏读走降级兜底，不得错读。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 55.0) with { SensorIndex = 9 },
        };

        Assert.Null(HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo));
    }

    [Fact]
    public void TryMap_MapsPackageTemperature_Power_Usage_AndThrottling()
    {
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 71.5),
            Reading(HwInfoReadingType.Temp, "CPU Core #0", "Core #0", 66.0),
            Reading(HwInfoReadingType.Temp, "CPU Core #1", "Core #1", 75.0),
            Reading(HwInfoReadingType.Power, "CPU Package Power", "Package Power", 28.3),
            Reading(HwInfoReadingType.Usage, "CPU Total", "Total", 42.5),
            Reading(HwInfoReadingType.Usage, "Core Thermal Throttling", "Throttling", 1.0),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(71.5, snapshot!.CpuPackageTemperatureCelsius);
        Assert.Equal(75.0, snapshot.MaxCoreTemperatureCelsius);
        Assert.Equal(28.3, snapshot.PackagePowerWatts);
        Assert.Equal(42.5, snapshot.CpuUsagePercent);
        Assert.True(snapshot.IsThermalThrottling);
        Assert.Equal(TelemetrySource.HwInfo, snapshot.Source);
    }

    [Fact]
    public void TryMap_MapsChineseLabels_InUtf8AndGbkDecodedForms()
    {
        // Temp 且含 Package/封装；Usage 且含 Total/总。UTF-8/GBK 解码残留都必须命中。
        // GBK 字节以 CP936 实测为准：封装=B7E2 D7B0、总=D7DC（严禁拍脑袋写码位）。
        var utf8 = HwInfoReadingMapper.TryMap(
            CpuSensors,
            new[] { Reading(HwInfoReadingType.Temp, "CPU Package", Utf8Mojibake("封装"), 60.0) },
            TelemetrySource.HwInfo);
        Assert.NotNull(utf8);
        Assert.Equal(60.0, utf8!.CpuPackageTemperatureCelsius);

        var gbk = HwInfoReadingMapper.TryMap(
            CpuSensors,
            new[]
            {
                Reading(HwInfoReadingType.Temp, "CPU Package", GbkMojibake(0xB7, 0xE2, 0xD7, 0xB0), 61.0),
                Reading(HwInfoReadingType.Usage, "CPU Total", GbkMojibake(0xD7, 0xDC), 33.0),
            },
            TelemetrySource.HwInfo);
        Assert.NotNull(gbk);
        Assert.Equal(61.0, gbk!.CpuPackageTemperatureCelsius);
        Assert.Equal(33.0, gbk.CpuUsagePercent);
    }

    [Fact]
    public void TryMap_PrefersCoreMaxSensor_OverPerCoreMaximum()
    {
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Core Max", "Core Max", 70.0),
            Reading(HwInfoReadingType.Temp, "CPU Core #0", "Core #0", 66.0),
            Reading(HwInfoReadingType.Temp, "CPU Core #1", "Core #1", 99.0),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        // Core Max 传感器优先（与 LibreHardwareTelemetryProvider 同口径）。
        Assert.Equal(70.0, snapshot!.MaxCoreTemperatureCelsius);
    }

    [Fact]
    public void TryMap_WithoutCoreMax_TakesMaximumOfCoreReadings_ExcludingDistanceAndAverage()
    {
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Core #0", "Core #0", 66.0),
            Reading(HwInfoReadingType.Temp, "CPU Core #1", "Core #1", 75.5),
            Reading(HwInfoReadingType.Temp, "Core Distance", "Distance", 99.0),
            Reading(HwInfoReadingType.Temp, "Core Average", "Average", 98.0),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(75.5, snapshot!.MaxCoreTemperatureCelsius);
    }

    [Fact]
    public void TryMap_ThrottlingOnlyWhenValuePositive()
    {
        var zero = HwInfoReadingMapper.TryMap(
            CpuSensors,
            new[] { Reading(HwInfoReadingType.Usage, "Core Thermal Throttling", "Throttling", 0.0) },
            TelemetrySource.HwInfo);
        Assert.Null(zero); // 四项全 miss → null（全未映射契约）。

        var positive = HwInfoReadingMapper.TryMap(
            CpuSensors,
            new[]
            {
                Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 55.0),
                Reading(HwInfoReadingType.Other, "HTC", "HTC", 1.0),
            },
            TelemetrySource.HwInfo);
        Assert.NotNull(positive);
        Assert.True(positive!.IsThermalThrottling);

        var negative = HwInfoReadingMapper.TryMap(
            CpuSensors,
            new[]
            {
                Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 55.0),
                Reading(HwInfoReadingType.Other, "Throttling", "Throttling", -1.0),
            },
            TelemetrySource.HwInfo);
        Assert.NotNull(negative);
        Assert.False(negative!.IsThermalThrottling);
    }

    [Fact]
    public void TryMap_WithOnlyUnmappedSensors_ReturnsNull_NotAllNullSnapshot()
    {
        // 与 LibreHardwareTelemetryProviderTests.TryRead_WithOnlyUnmappedSensors 契约对齐：
        // 全 miss 必须交 null，让降级链路继续往下走。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "Motherboard", "Motherboard", 40.0),
            Reading(HwInfoReadingType.Fan, "CPU Fan", "CPU Fan", 1200.0),
            Reading(HwInfoReadingType.Clock, "Core Clocks", "Clocks", 4000.0),
        };

        Assert.Null(HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void TryMap_FiltersNonFiniteValues(double badValue)
    {
        // NaN/±∞ 不入库（与 EffectiveTemperatureCelsius 同口径）：坏 Package 值不得
        // 既入库又挡掉后续有效读数。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", badValue),
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package P-Core", 61.0),
            Reading(HwInfoReadingType.Temp, "CPU Core #0", "Core #0", badValue),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(61.0, snapshot!.CpuPackageTemperatureCelsius);
        Assert.Null(snapshot.MaxCoreTemperatureCelsius);
    }

    [Fact]
    public void TryMap_EmptyLabelUser_FallsBackToLabelOrig()
    {
        // 全 NUL LabelUser → 空串，映射必须回落 LabelOrig（"Package" 在 Orig 侧）。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", string.Empty, 64.0, unit: string.Empty),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(64.0, snapshot!.CpuPackageTemperatureCelsius);
    }

    [Fact]
    public void TryMap_MissingSensors_StayNull()
    {
        // 只有温度：功耗/占用留 null 禁瞎映射。
        var snapshot = HwInfoReadingMapper.TryMap(
            CpuSensors,
            new[] { Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 50.0) },
            TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(50.0, snapshot!.CpuPackageTemperatureCelsius);
        Assert.Null(snapshot.MaxCoreTemperatureCelsius);
        Assert.Null(snapshot.PackagePowerWatts);
        Assert.Null(snapshot.CpuUsagePercent);
        Assert.False(snapshot.IsThermalThrottling);
    }

    // ===== 评审必修（t14 OCR 必修-2）：Unit 校验/换算——华氏度不得按摄氏度入库 =====

    [Fact]
    public void TryMap_FahrenheitTemperatureUnit_ConvertsToCelsius()
    {
        // 150°F 按 150°C 入库会让 Auto 策略恒判高温强冷——必须换算成 65.56°C。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 150.0, unit: "°F"),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal((150.0 - 32) * 5 / 9, snapshot!.CpuPackageTemperatureCelsius!.Value, 9);
    }

    [Theory]
    [InlineData("F")]
    [InlineData("℉")]
    [InlineData("degF")]
    [InlineData("fahrenheit")]
    public void TryMap_FahrenheitUnitVariants_AlsoConvertToCelsius(string unit)
    {
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 32.0, unit: unit),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(0.0, snapshot!.CpuPackageTemperatureCelsius!.Value, 9);
    }

    [Fact]
    public void TryMap_CoreTemperaturesInFahrenheit_AlsoConverted()
    {
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Core #0", "Core #0", 122.0, unit: "°F"), // 50°C
            Reading(HwInfoReadingType.Temp, "CPU Core #1", "Core #1", 212.0, unit: "°F"), // 100°C
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        // 各 Core 温度取最大（换算后 100°C）；若未换算会交 212「°C」——恒判高温强冷的病灶。
        Assert.Equal(100.0, snapshot!.MaxCoreTemperatureCelsius!.Value, 6);
    }

    [Theory]
    [InlineData("K")]
    [InlineData("RPM")]
    [InlineData("totally-unknown")]
    public void TryMap_TemperatureWithUnknownNonEmptyUnit_Rejected(string unit)
    {
        // 非 °C 且非华氏可换算的温度单位：拒收禁瞎入库（字段留 null，全 miss 交 null 快照）。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 55.0, unit: unit),
        };

        Assert.Null(HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo));
    }

    [Theory]
    [InlineData("")]
    [InlineData("°C")]
    [InlineData("℃")]
    [InlineData("degC")]
    public void TryMap_CelsiusOrEmptyUnit_RemainsAsIs(string unit)
    {
        // 空单位按 °C 兼容既有口径；显式摄氏标记原值入库（不回归既有用例口径）。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Temp, "CPU Package", "Package", 55.5, unit: unit),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(55.5, snapshot!.CpuPackageTemperatureCelsius);
    }

    [Fact]
    public void TryMap_PowerAndUsageUnits_NeverConvertedOrRejected()
    {
        // 修法范围仅温度（评审点即「非 °C 温度读数」）：功耗/占用单位不换算不拒收，不回归。
        var readings = new[]
        {
            Reading(HwInfoReadingType.Power, "CPU Package Power", "Package Power", 28.3, unit: "W"),
            Reading(HwInfoReadingType.Usage, "CPU Total", "Total", 42.5, unit: "%"),
        };

        var snapshot = HwInfoReadingMapper.TryMap(CpuSensors, readings, TelemetrySource.HwInfo);

        Assert.NotNull(snapshot);
        Assert.Equal(28.3, snapshot!.PackagePowerWatts);
        Assert.Equal(42.5, snapshot.CpuUsagePercent);
    }
}

using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// LibreHardwareTelemetryProvider 映射契约：经 ILibreHardwareProbe seam 注入假读数，
/// 验证温度/功耗/占用/降频映射、Core #N 最大回退与 Dispose 语义，不碰真 LibreHardwareMonitor。
/// </summary>
public sealed class LibreHardwareTelemetryProviderTests
{
    private sealed class FakeLibreHardwareProbe : ILibreHardwareProbe
    {
        public IReadOnlyList<LibreHardwareSensorReading> Readings { get; set; }
            = Array.Empty<LibreHardwareSensorReading>();

        public bool Succeeds { get; set; } = true;

        public Exception? ExceptionToThrow { get; set; }

        public bool Disposed { get; private set; }

        public string? LastError { get; set; }

        public bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings)
        {
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            readings = Readings;
            return Succeeds;
        }

        public void Dispose() => Disposed = true;
    }

    private static LibreHardwareSensorReading Temperature(string name, double? value)
        => new(name, LibreHardwareSensorKind.Temperature, value);

    private static LibreHardwareSensorReading Power(string name, double? value)
        => new(name, LibreHardwareSensorKind.Power, value);

    private static LibreHardwareSensorReading Load(string name, double? value)
        => new(name, LibreHardwareSensorKind.Load, value);

    [Fact]
    public void TryRead_MapsTemperaturePowerLoadAndSource()
    {
        var probe = new FakeLibreHardwareProbe
        {
            Readings = new[]
            {
                Temperature("CPU Package", 71.5),
                Temperature("CPU Core Max", 75.0),
                Power("CPU Package", 28.3),
                Load("CPU Total", 42.5),
            },
        };
        var provider = new LibreHardwareTelemetryProvider(probe);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);

        Assert.Equal(TelemetrySource.LibreHardwareMonitor, snapshot.Source);
        Assert.Equal(71.5, snapshot.CpuPackageTemperatureCelsius);
        Assert.Equal(75.0, snapshot.MaxCoreTemperatureCelsius);
        Assert.Equal(28.3, snapshot.PackagePowerWatts);
        Assert.Equal(42.5, snapshot.CpuUsagePercent);
        Assert.False(snapshot.IsThermalThrottling);
    }

    [Fact]
    public void TryRead_WithoutCoreMaxSensor_UsesMaxOfCpuCoreN_ExcludingDistanceAndAverage()
    {
        var probe = new FakeLibreHardwareProbe
        {
            Readings = new[]
            {
                Temperature("CPU Package", 71.5),
                Temperature("CPU Core #1", 70.0),
                Temperature("CPU Core #2", 68.0),
                // 真实 LHM 命名形如「CPU Core #1 Distance to TjMax」，值 90 大于 70，
                // 若排除逻辑被删，perCoreMax 会取到 90 而使断言失败。
                Temperature("CPU Core #1 Distance to TjMax", 90.0),
                Temperature("CPU Core #1 Average", 88.0),
            },
        };
        var provider = new LibreHardwareTelemetryProvider(probe);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(70.0, snapshot.MaxCoreTemperatureCelsius);
    }

    [Fact]
    public void TryRead_ThrottlingSensorWithPositiveValue_SetsThrottling()
    {
        var probe = new FakeLibreHardwareProbe
        {
            Readings = new[]
            {
                Temperature("CPU Package", 65.0),
                Temperature("CPU Throttling", 1.0),
            },
        };
        var provider = new LibreHardwareTelemetryProvider(probe);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        Assert.True(snapshot.IsThermalThrottling);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    public void TryRead_ThrottlingSensorWithNonPositiveValue_DoesNotSetThrottling(double value)
    {
        var probe = new FakeLibreHardwareProbe
        {
            Readings = new[]
            {
                Temperature("CPU Package", 65.0),
                Temperature("CPU Throttling", value),
            },
        };
        var provider = new LibreHardwareTelemetryProvider(probe);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        // 只认 > 0（LibreHardwareTelemetryProvider.cs:90）：0/-1 是无效/无符号读数，
        // 不推断降频。
        Assert.False(snapshot.IsThermalThrottling);
    }

    [Theory]
    [InlineData("Tctl", 70.0)]
    [InlineData("GPU Core", 30.0)]
    public void TryRead_WithOnlyUnmappedSensors_ReturnsFalseWithNullSnapshot(string name, double value)
    {
        // 探针有读数但四项都映射不上（换机型/换 LHM 版本导致的名称变化），
        // 必须返回 false 而不是交出全 null 的有效快照，否则 Fallback 降级链路静默失效。
        var probe = new FakeLibreHardwareProbe
        {
            Readings = new[]
            {
                Temperature(name, value),
                Load("GPU Total", value),
                Power("GPU Power", value),
            },
        };
        var provider = new LibreHardwareTelemetryProvider(probe);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
    }

    [Fact]
    public void TryRead_WhenProbeFailsOrThrows_ReturnsFalseWithNullSnapshot()
    {
        var failing = new LibreHardwareTelemetryProvider(new FakeLibreHardwareProbe { Succeeds = false });
        Assert.False(failing.TryRead(out var nullSnapshot));
        Assert.Null(nullSnapshot);

        var throwing = new LibreHardwareTelemetryProvider(
            new FakeLibreHardwareProbe { ExceptionToThrow = new InvalidOperationException("probe boom") });
        var exception = Record.Exception(() =>
        {
            Assert.False(throwing.TryRead(out var throwSnapshot));
            Assert.Null(throwSnapshot);
        });
        Assert.Null(exception);
    }

    [Fact]
    public void Dispose_DisposesProbe_AndSubsequentTryReadReturnsFalse()
    {
        var probe = new FakeLibreHardwareProbe
        {
            Readings = new[] { Temperature("CPU Package", 65.0) },
        };
        var provider = new LibreHardwareTelemetryProvider(probe);
        Assert.True(provider.TryRead(out _));

        provider.Dispose();

        Assert.True(probe.Disposed);
        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
    }
}

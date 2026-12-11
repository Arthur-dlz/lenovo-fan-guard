using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// 无管理员降级链路的真实 Provider 组合契约：用 fake 探针 + 队列式 SystemTimes 源
/// 复刻 TrayApplicationContext 的生产接线
/// （LibreHardwareTelemetryProvider → FallbackTelemetryProvider ← SystemTimesTelemetryProvider），
/// 验证主源不可用或仅功耗无温度时整体切降级快照；不碰真实 LHM/Win32。
/// </summary>
public sealed class TelemetryFallbackChainTests
{
    private sealed class UnavailableLibreHardwareProbe : ILibreHardwareProbe
    {
        public string? LastError => null;

        public bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings)
        {
            readings = Array.Empty<LibreHardwareSensorReading>();
            return false;
        }

        public void Dispose()
        {
        }
    }

    private sealed class PowerOnlyLibreHardwareProbe : ILibreHardwareProbe
    {
        public string? LastError => null;

        public bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings)
        {
            readings = new[]
            {
                new LibreHardwareSensorReading("CPU Package", LibreHardwareSensorKind.Power, 20.0),
            };
            return true;
        }

        public void Dispose()
        {
        }
    }

    private sealed class QueueSystemTimesSource : ISystemTimesSource
    {
        private readonly Queue<SystemTimesSample> _samples = new();

        public QueueSystemTimesSource(params SystemTimesSample[] samples)
        {
            foreach (var sample in samples)
            {
                _samples.Enqueue(sample);
            }
        }

        public bool TryRead(out SystemTimesSample sample)
        {
            if (_samples.Count > 0)
            {
                sample = _samples.Dequeue();
                return true;
            }

            sample = default;
            return false;
        }
    }

    private static SystemTimesSample Sample(ulong idle, ulong kernel, ulong user)
        => new(idle, kernel, user);

    // ===== t14 三级降级链（LHM → HWiNFO → SystemTimes）+ 占用率独立补齐（既有两个 Chain_* 用例不改）=====

    private sealed class TemperatureLibreHardwareProbe : ILibreHardwareProbe
    {
        public string? LastError => null;

        public bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings)
        {
            readings = new[]
            {
                new LibreHardwareSensorReading("CPU Package", LibreHardwareSensorKind.Temperature, 70.0),
            };
            return true;
        }

        public void Dispose()
        {
        }
    }

    private sealed class FakeHwInfoSharedMemorySource : IHwInfoSharedMemorySource
    {
        public byte[]? Bytes { get; set; }

        public bool TryReadBytes(out byte[] bytes)
        {
            if (Bytes is null)
            {
                bytes = Array.Empty<byte>();
                return false;
            }

            bytes = Bytes;
            return true;
        }

        public void Dispose()
        {
        }
    }

    private static byte[] HwInfoBlock(long pollTime, double? temperature, double? usage)
    {
        var readings = new List<HwInfoBlockBuilder.ReadingSpec>();
        if (temperature is { } t)
        {
            readings.Add(new HwInfoBlockBuilder.ReadingSpec(1, 0, 1, "CPU Package", "Package", "°C", t));
        }

        if (usage is { } u)
        {
            readings.Add(new HwInfoBlockBuilder.ReadingSpec(7, 0, 2, "CPU Total", "Total", "%", u));
        }

        return HwInfoBlockBuilder.Build(
            pollTime: pollTime,
            sensors: new[] { new HwInfoBlockBuilder.SensorSpec(11, 0, "CPU [#0]: Intel", "CPU") },
            readings: readings);
    }

    private static HwInfoTelemetryProvider HwInfoProvider(byte[]? bytes)
        => new(new FakeHwInfoSharedMemorySource { Bytes = bytes });

    private static HwInfoTelemetryProvider HwInfoProvider(double? temperature, double? usage)
        => HwInfoProvider(HwInfoBlock(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), temperature, usage));

    [Fact]
    public void Chain_WhenLibreHardwareHasFiniteTemperature_LhmWins_OverHwInfo()
    {
        var lhm = new LibreHardwareTelemetryProvider(new TemperatureLibreHardwareProbe());
        using var hwinfo = HwInfoProvider(temperature: 55.0, usage: 10.0);
        var inner = new FallbackTelemetryProvider(hwinfo, new SystemTimesTelemetryProvider(new QueueSystemTimesSource()));
        var chain = new FallbackTelemetryProvider(lhm, inner);

        Assert.True(chain.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        // 主源给出有限温度 → 原样返回主快照（整体切换、不合并）。
        Assert.Equal(TelemetrySource.LibreHardwareMonitor, snapshot!.Source);
        Assert.Equal(70.0, snapshot.CpuPackageTemperatureCelsius);
    }

    [Fact]
    public void Chain_WhenLibreHardwareHasNoTemperature_UsesHwInfoWithHwInfoSource()
    {
        var lhm = new LibreHardwareTelemetryProvider(new PowerOnlyLibreHardwareProbe());
        using var hwinfo = HwInfoProvider(temperature: 55.0, usage: 10.0);
        var inner = new FallbackTelemetryProvider(hwinfo, new SystemTimesTelemetryProvider(new QueueSystemTimesSource()));
        var chain = new FallbackTelemetryProvider(lhm, inner);

        Assert.True(chain.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(TelemetrySource.HwInfo, snapshot!.Source);
        Assert.Equal(55.0, snapshot.CpuPackageTemperatureCelsius);
    }

    [Fact]
    public void Chain_WhenNeitherLhmNorHwInfoHasTemperature_UsesSystemTimesFallback()
    {
        var lhm = new LibreHardwareTelemetryProvider(new UnavailableLibreHardwareProbe());
        using var hwinfo = HwInfoProvider(temperature: null, usage: null); // 共享内存缺失。
        var fallback = new SystemTimesTelemetryProvider(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(1100, 2200, 1100)));
        var chain = new FallbackTelemetryProvider(
            lhm, new FallbackTelemetryProvider(hwinfo, fallback));

        Assert.False(chain.TryRead(out _)); // 首次建立 GetSystemTimes 基线。
        Assert.True(chain.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(TelemetrySource.SystemTimesFallback, snapshot!.Source);
        Assert.Equal(200 * 100.0 / 300, snapshot.CpuUsagePercent!.Value, 6);
    }

    [Fact]
    public void Chain_WhenAllSourcesUnavailable_ReturnsFalse_EnricherDoesNotRescue()
    {
        var lhm = new LibreHardwareTelemetryProvider(new UnavailableLibreHardwareProbe());
        using var hwinfo = HwInfoProvider(temperature: null, usage: null);
        var fallback = new SystemTimesTelemetryProvider(new QueueSystemTimesSource()); // 无样本。
        var inner = new FallbackTelemetryProvider(lhm, new FallbackTelemetryProvider(hwinfo, fallback));
        var chain = new CpuUsageEnrichingProvider(
            inner, new QueueSystemTimesSource(
                Sample(1000, 2000, 1000),
                Sample(1100, 2200, 1100)));

        // enricher 只补 null 不救败：inner false 必须原样 false（保住 Tray 3-strikes 连续失败判定）。
        Assert.False(chain.TryRead(out var snapshot));
        Assert.Null(snapshot);
    }

    [Fact]
    public void Enricher_FillsNullUsage_OnWinningSnapshot_WithoutOverridingSource()
    {
        var lhm = new LibreHardwareTelemetryProvider(new UnavailableLibreHardwareProbe());
        using var hwinfo = HwInfoProvider(temperature: 55.0, usage: null); // 温度有、占用无。
        var inner = new FallbackTelemetryProvider(hwinfo, new SystemTimesTelemetryProvider(new QueueSystemTimesSource()));
        var chain = new CpuUsageEnrichingProvider(
            inner, new QueueSystemTimesSource(
                Sample(1000, 2000, 1000),
                Sample(1100, 2200, 1100)));

        // 首拍：enricher 自持 sampler 只建基线，占用留 null。
        Assert.True(chain.TryRead(out var first));
        Assert.NotNull(first);
        Assert.Equal(TelemetrySource.HwInfo, first!.Source);
        Assert.Null(first.CpuUsagePercent);

        // 次拍：null 占用被独立补齐，温度/来源不被改写。
        Assert.True(chain.TryRead(out var second));
        Assert.NotNull(second);
        Assert.Equal(TelemetrySource.HwInfo, second!.Source);
        Assert.Equal(55.0, second.CpuPackageTemperatureCelsius);
        Assert.Equal(200 * 100.0 / 300, second.CpuUsagePercent!.Value, 6);
    }

    [Fact]
    public void Enricher_DoesNotOverwriteExistingUsage()
    {
        var lhm = new LibreHardwareTelemetryProvider(new UnavailableLibreHardwareProbe());
        using var hwinfo = HwInfoProvider(temperature: 55.0, usage: 42.5);
        var inner = new FallbackTelemetryProvider(hwinfo, new SystemTimesTelemetryProvider(new QueueSystemTimesSource()));
        var chain = new CpuUsageEnrichingProvider(
            inner, new QueueSystemTimesSource(
                Sample(1000, 2000, 1000),
                Sample(1100, 2200, 1100)));

        Assert.True(chain.TryRead(out var first));
        Assert.True(chain.TryRead(out var second));
        Assert.Equal(42.5, first!.CpuUsagePercent);
        Assert.Equal(42.5, second!.CpuUsagePercent); // 非 null 不覆盖。
    }

    [Fact]
    public void Chain_WhenLibreHardwareUnavailable_UsesSystemTimesUsageFallback()
    {
        var primary = new LibreHardwareTelemetryProvider(new UnavailableLibreHardwareProbe());
        var fallback = new SystemTimesTelemetryProvider(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(1100, 2200, 1100)));
        var chain = new FallbackTelemetryProvider(primary, fallback);

        // 首次只建立 GetSystemTimes 基线；第二次给出占用率降级快照。
        Assert.False(chain.TryRead(out _));
        Assert.True(chain.TryRead(out var snapshot));
        Assert.NotNull(snapshot);

        Assert.Equal(TelemetrySource.SystemTimesFallback, snapshot.Source);
        Assert.Null(snapshot.CpuPackageTemperatureCelsius);
        Assert.Null(snapshot.MaxCoreTemperatureCelsius);
        Assert.Null(snapshot.PackagePowerWatts);
        Assert.Equal(200 * 100.0 / 300, snapshot.CpuUsagePercent!.Value, 6);
        Assert.False(snapshot.IsThermalThrottling);
    }

    [Fact]
    public void Chain_WhenLibreHardwareHasNoTemperature_UsesSystemTimesFallback()
    {
        var primary = new LibreHardwareTelemetryProvider(new PowerOnlyLibreHardwareProbe());

        // 前置确认：LHM Provider 自身可用（功耗非空），但温度缺失。
        Assert.True(primary.TryRead(out var primarySnapshot));
        Assert.NotNull(primarySnapshot);
        Assert.Equal(20.0, primarySnapshot.PackagePowerWatts);
        Assert.Null(primarySnapshot.CpuPackageTemperatureCelsius);

        var fallback = new SystemTimesTelemetryProvider(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(1100, 2200, 1100)));
        var chain = new FallbackTelemetryProvider(primary, fallback);

        Assert.False(chain.TryRead(out _));
        Assert.True(chain.TryRead(out var snapshot));
        Assert.NotNull(snapshot);

        // “整体切换、不合并”：降级快照里主源的功耗必须被丢弃。
        Assert.Equal(TelemetrySource.SystemTimesFallback, snapshot.Source);
        Assert.Null(snapshot.PackagePowerWatts);
        Assert.Null(snapshot.CpuPackageTemperatureCelsius);
        Assert.Equal(200 * 100.0 / 300, snapshot.CpuUsagePercent!.Value, 6);
    }
}

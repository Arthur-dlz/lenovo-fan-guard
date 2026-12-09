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

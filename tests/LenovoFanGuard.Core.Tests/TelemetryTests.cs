using System.Diagnostics.CodeAnalysis;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// 遥测降级与兜底契约：GetSystemTimes 占用率采样、降级 Provider、主备选择与 LHM 骨架。
/// 全部使用 fake 数据源/提供器，不调用真实 Win32 API，不写文件。
/// </summary>
public sealed class TelemetryTests
{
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

    private sealed class StubTelemetryProvider(Func<TelemetrySnapshot?> read) : ITelemetryProvider
    {
        public int Calls { get; private set; }

        public bool TryRead([NotNullWhen(true)] out TelemetrySnapshot? snapshot)
        {
            Calls++;
            var result = read();
            snapshot = result;
            return result is not null;
        }
    }

    private static SystemTimesSample Sample(ulong idle, ulong kernel, ulong user)
        => new(idle, kernel, user);

    private static TelemetrySnapshot FallbackSnapshot()
        => new(null, null, null, 50.0, false, TelemetrySource.SystemTimesFallback);

    // --- SystemTimesCpuUsageSampler ---

    [Fact]
    public void Sampler_FirstRead_ReturnsFalse()
    {
        var sampler = new SystemTimesCpuUsageSampler(
            new QueueSystemTimesSource(Sample(1000, 2000, 1000)));

        Assert.False(sampler.TryGetUsagePercent(out var usage));
        Assert.Equal(0, usage);
    }

    [Fact]
    public void Sampler_ComputesUsageFromDeltas()
    {
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(1100, 2200, 1100)));

        Assert.False(sampler.TryGetUsagePercent(out _));
        Assert.True(sampler.TryGetUsagePercent(out var usage));

        // Δidle=100，Δkernel=200，Δuser=100 → 忙时 200/300
        Assert.Equal(200 * 100.0 / 300, usage, 6);
    }

    [Fact]
    public void Sampler_AllIdle_ReturnsZero()
    {
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(1300, 2200, 1100)));

        Assert.False(sampler.TryGetUsagePercent(out _));
        Assert.True(sampler.TryGetUsagePercent(out var usage));
        Assert.Equal(0, usage);
    }

    [Fact]
    public void Sampler_NoIdleDelta_ReturnsHundred()
    {
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(1000, 2200, 1100)));

        Assert.False(sampler.TryGetUsagePercent(out _));
        Assert.True(sampler.TryGetUsagePercent(out var usage));
        Assert.Equal(100, usage);
    }

    [Fact]
    public void Sampler_IdleDeltaExceedsBusyDelta_ReturnsFalseWithoutUsage()
    {
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(2000, 2100, 1000)));

        Assert.False(sampler.TryGetUsagePercent(out _)); // 建基线
        // Δidle=1000 > Δkernel+Δuser=100：不可信源，走 SystemTimesCpuUsageSampler.cs:53-56
        // 的守卫返回 false，usage 保持 0（不给出负占用率）。
        Assert.False(sampler.TryGetUsagePercent(out var usage));
        Assert.Equal(0, usage);
    }

    [Theory]
    [InlineData(1000UL, 2000UL, 1000UL)]
    [InlineData(0UL, 0UL, 0UL)]
    [InlineData(ulong.MaxValue, ulong.MaxValue, ulong.MaxValue)]
    public void Sampler_IdenticalSamples_ReturnsFalseWithoutNaN(ulong idle, ulong kernel, ulong user)
    {
        var sample = Sample(idle, kernel, user);
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource(sample, sample));

        Assert.False(sampler.TryGetUsagePercent(out _));

        // 两次读数完全相同：delta 全 0，必须走防除零分支返回 false，usage 保持 0 而非 NaN。
        Assert.False(sampler.TryGetUsagePercent(out var usage));
        Assert.False(double.IsNaN(usage));
        Assert.Equal(0, usage);
    }

    [Fact]
    public void Sampler_CounterRegression_ReturnsFalseOnce()
    {
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(900, 1900, 900)));

        Assert.False(sampler.TryGetUsagePercent(out _));
        Assert.False(sampler.TryGetUsagePercent(out _));
    }

    [Fact]
    public void Sampler_AfterCounterRegression_NextReadRecovers()
    {
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(900, 1900, 900),
            Sample(1000, 2000, 1000)));

        Assert.False(sampler.TryGetUsagePercent(out _)); // 建基线
        Assert.False(sampler.TryGetUsagePercent(out _)); // 计数回退当次
        Assert.True(sampler.TryGetUsagePercent(out var usage)); // 回退后恢复
        // 相对回退后基线：Δidle=100，Δkernel=100，Δuser=100 → 50%
        Assert.Equal(50, usage);
    }

    [Fact]
    public void Sampler_SourceFailure_ReturnsFalse()
    {
        var sampler = new SystemTimesCpuUsageSampler(new QueueSystemTimesSource());

        Assert.False(sampler.TryGetUsagePercent(out _));
    }

    // --- SystemTimesTelemetryProvider ---

    [Fact]
    public void SystemTimesProvider_FirstRead_ReturnsFalse()
    {
        var provider = new SystemTimesTelemetryProvider(
            new QueueSystemTimesSource(Sample(1000, 2000, 1000)));

        Assert.False(provider.TryRead(out _));
    }

    [Fact]
    public void SystemTimesProvider_SecondRead_ReturnsFallbackSnapshot()
    {
        var provider = new SystemTimesTelemetryProvider(new QueueSystemTimesSource(
            Sample(1000, 2000, 1000),
            Sample(1100, 2200, 1100)));

        Assert.False(provider.TryRead(out _));
        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);

        Assert.Equal(TelemetrySource.SystemTimesFallback, snapshot.Source);
        Assert.Null(snapshot.CpuPackageTemperatureCelsius);
        Assert.Null(snapshot.MaxCoreTemperatureCelsius);
        Assert.Null(snapshot.PackagePowerWatts);
        Assert.Equal(200 * 100.0 / 300, snapshot.CpuUsagePercent!.Value, 6);
        Assert.False(snapshot.IsThermalThrottling);
    }

    [Fact]
    public void SystemTimesProvider_SourceFailure_ReturnsFalse()
    {
        var provider = new SystemTimesTelemetryProvider(new QueueSystemTimesSource());

        Assert.False(provider.TryRead(out _));
    }

    // --- FallbackTelemetryProvider ---

    [Fact]
    public void Fallback_ReturnsPrimarySnapshotVerbatim_WhenTemperaturePresent()
    {
        var primarySnapshot = new TelemetrySnapshot(
            62.0, 68.0, 35.5, 42.0, true, TelemetrySource.LibreHardwareMonitor);
        var primary = new StubTelemetryProvider(() => primarySnapshot);
        var fallback = new StubTelemetryProvider(() => FallbackSnapshot());
        var provider = new FallbackTelemetryProvider(primary, fallback);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);

        Assert.Same(primarySnapshot, snapshot);
        Assert.Equal(62.0, snapshot.CpuPackageTemperatureCelsius);
        Assert.Equal(68.0, snapshot.MaxCoreTemperatureCelsius);
        Assert.Equal(35.5, snapshot.PackagePowerWatts);
        Assert.Equal(42.0, snapshot.CpuUsagePercent);
        Assert.True(snapshot.IsThermalThrottling);
        Assert.Equal(TelemetrySource.LibreHardwareMonitor, snapshot.Source);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public void Fallback_ReturnsPrimary_WhenOnlyMaxCoreTemperaturePresent()
    {
        var primarySnapshot = new TelemetrySnapshot(
            null, 68.0, 35.5, 42.0, false, TelemetrySource.LibreHardwareMonitor);
        var primary = new StubTelemetryProvider(() => primarySnapshot);
        var fallback = new StubTelemetryProvider(() => FallbackSnapshot());
        var provider = new FallbackTelemetryProvider(primary, fallback);

        // Package 温度缺失但 Core Max 有值也必须保留主快照：锁 FallbackTelemetryProvider.cs:24-26
        // 的 `Package is not null || MaxCore is not null` 两支；现有用例 Package 非空，
        // 删掉 || 也不会红，本用例专门覆盖 Core Max 这一支。
        Assert.True(provider.TryRead(out var snapshot));
        Assert.Same(primarySnapshot, snapshot);
        Assert.Null(snapshot.CpuPackageTemperatureCelsius);
        Assert.Equal(68.0, snapshot.MaxCoreTemperatureCelsius);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public void Fallback_UsesFallback_WhenPrimaryFails()
    {
        var fallbackSnapshot = FallbackSnapshot();
        var provider = new FallbackTelemetryProvider(
            new StubTelemetryProvider(() => null),
            new StubTelemetryProvider(() => fallbackSnapshot));

        Assert.True(provider.TryRead(out var snapshot));
        Assert.Same(fallbackSnapshot, snapshot);
    }

    [Fact]
    public void Fallback_UsesFallback_WhenPrimaryHasNoTemperature()
    {
        var noTemperature = new TelemetrySnapshot(
            null, null, 20.0, 40.0, false, TelemetrySource.LibreHardwareMonitor);
        var fallbackSnapshot = FallbackSnapshot();
        var provider = new FallbackTelemetryProvider(
            new StubTelemetryProvider(() => noTemperature),
            new StubTelemetryProvider(() => fallbackSnapshot));

        Assert.True(provider.TryRead(out var snapshot));
        Assert.Same(fallbackSnapshot, snapshot);
    }

    [Fact]
    public void Fallback_ReturnsFalse_WhenPrimaryHasNoTemperature_AndFallbackFails()
    {
        var noTemperature = new TelemetrySnapshot(
            null, null, 20.0, 40.0, false, TelemetrySource.LibreHardwareMonitor);
        var provider = new FallbackTelemetryProvider(
            new StubTelemetryProvider(() => noTemperature),
            new StubTelemetryProvider(() => null));

        Assert.False(provider.TryRead(out _));
    }

    [Fact]
    public void Fallback_ReturnsFalse_WhenBothProvidersFail()
    {
        var provider = new FallbackTelemetryProvider(
            new StubTelemetryProvider(() => null),
            new StubTelemetryProvider(() => null));

        Assert.False(provider.TryRead(out _));
    }
}

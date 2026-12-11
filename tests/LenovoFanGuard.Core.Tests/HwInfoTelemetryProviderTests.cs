using System.Text;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// HWiNFO 共享内存遥测 Provider 契约：缺失映射 false 不抛、新鲜→true 且 Source=HwInfo、
/// 12h 停更防冻结（过旧/跨轮不推进→false 且含『停更』诊断，冻结旧值不得出快照）、
/// PollTime 越域/负龄期不判新鲜、语义映射全 miss→false 不出全 null 快照。
/// 经 IHwInfoSharedMemorySource seam 注入字节块，不碰真实映射；时钟可注入。
/// </summary>
public sealed class HwInfoTelemetryProviderTests
{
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

    private sealed class FakeClock
    {
        public DateTimeOffset Now { get; set; }
    }

    private static HwInfoBlockBuilder.ReadingSpec Reading(
        uint type, string labelOrig, string labelUser, double value, string unit = "", uint sensorIndex = 0)
        => new(type, sensorIndex, 1, labelOrig, labelUser, unit, value);

    private static (HwInfoTelemetryProvider Provider, FakeHwInfoSharedMemorySource Source, FakeClock Clock) Create(
        byte[]? bytes,
        long pollTimeUnixSeconds)
    {
        var source = new FakeHwInfoSharedMemorySource { Bytes = bytes };
        var clock = new FakeClock { Now = DateTimeOffset.FromUnixTimeSeconds(pollTimeUnixSeconds + 30) };
        var provider = new HwInfoTelemetryProvider(
            source,
            new HwInfoFreshness(TimeSpan.FromSeconds(60)),
            () => clock.Now);
        return (provider, source, clock);
    }

    private static byte[] FreshBlock(long pollTimeUnixSeconds) => HwInfoBlockBuilder.Build(
        pollTime: pollTimeUnixSeconds,
        sensors: new[] { CpuSensor },
        readings: new[]
        {
            Reading(1, "CPU Package", "Package", 55.5, "°C"),
            Reading(5, "CPU Package Power", "Package Power", 28.3, "W"),
            Reading(7, "CPU Total", "Total", 42.5, "%"),
        });

    [Fact]
    public void TryRead_WhenSharedMemoryMissing_ReturnsFalseWithoutThrowing()
    {
        var (provider, _, _) = Create(bytes: null, pollTimeUnixSeconds: 1_800_000_000);

        var exception = Record.Exception(() =>
        {
            Assert.False(provider.TryRead(out var snapshot));
            Assert.Null(snapshot);
        });
        Assert.Null(exception);
    }

    [Fact]
    public void TryRead_WithGarbageBytes_ReturnsFalseWithoutThrowing()
    {
        var (provider, source, _) = Create(bytes: new byte[200], pollTimeUnixSeconds: 1_800_000_000);
        source.Bytes = Encoding.Latin1.GetBytes("this is not a shared memory block at all, just junk bytes");

        var exception = Record.Exception(() =>
        {
            Assert.False(provider.TryRead(out var snapshot));
            Assert.Null(snapshot);
        });
        Assert.Null(exception);
    }

    [Fact]
    public void TryRead_WithFreshMappedReadings_ReturnsSnapshotWithHwInfoSource()
    {
        var (provider, _, _) = Create(FreshBlock(1_800_000_000), pollTimeUnixSeconds: 1_800_000_000);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(TelemetrySource.HwInfo, snapshot!.Source);
        Assert.Equal(55.5, snapshot.CpuPackageTemperatureCelsius);
        Assert.Equal(28.3, snapshot.PackagePowerWatts);
        Assert.Equal(42.5, snapshot.CpuUsagePercent);
    }

    [Fact]
    public void TryRead_WhenPollTimeTooOld_ReturnsFalseAndRecordsStaleDiagnostic()
    {
        // 12h 停更防冻结：PollTime 龄期 > 60s 即判 HWiNFO 停更，不得把冻结旧值当新鲜温度。
        var pollTime = 1_800_000_000L;
        var (provider, _, clock) = Create(FreshBlock(pollTime), pollTimeUnixSeconds: pollTime);
        clock.Now = DateTimeOffset.FromUnixTimeSeconds(pollTime + 120);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
        Assert.NotNull(provider.LastError);
        Assert.Contains("停更", provider.LastError);
    }

    [Fact]
    public void TryRead_WhenFrozenAcrossRounds_NeverEmitsStaleSnapshot()
    {
        // 同一字节块（PollTime 冻结）跨轮不得出快照：第一轮新鲜，时钟推进后必须 false。
        var pollTime = 1_800_000_000L;
        var block = FreshBlock(pollTime);
        var (provider, _, clock) = Create(block, pollTimeUnixSeconds: pollTime);

        Assert.True(provider.TryRead(out var first));
        Assert.NotNull(first);

        clock.Now = DateTimeOffset.FromUnixTimeSeconds(pollTime + 90);
        Assert.False(provider.TryRead(out var second));
        Assert.Null(second); // 冻结旧值严禁参与强冷触发。
        Assert.Contains("停更", provider.LastError);
    }

    [Fact]
    public void TryRead_RepeatedUnchangedWithinThreshold_StaysFresh()
    {
        // 1s 采样 vs HWiNFO 2s 轮询：阈值内跨轮不推进不得误判停更（对抗审查确认的取舍）。
        var pollTime = 1_800_000_000L;
        var (provider, _, clock) = Create(FreshBlock(pollTime), pollTimeUnixSeconds: pollTime);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(provider.TryRead(out var snapshot));
            Assert.NotNull(snapshot);
            clock.Now = clock.Now.AddSeconds(1);
        }
    }

    [Fact]
    public void TryRead_WithOnlyUnmappedReadings_ReturnsFalseWithNullSnapshot()
    {
        // 在线但语义映射全 miss → false 不出全 null 快照（对齐 LHM 契约）。
        var block = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            sensors: new[] { CpuSensor },
            readings: new[]
            {
                Reading(1, "Motherboard", "Motherboard", 40.0, "°C"),
                Reading(3, "CPU Fan", "CPU Fan", 1200.0, "RPM"),
            });
        var (provider, _, _) = Create(block, pollTimeUnixSeconds: 1_800_000_000);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
    }

    [Fact]
    public void TryRead_WhenPollTimeOutOfDomain_ReturnsFalseNotFresh()
    {
        var (provider, _, _) = Create(
            FreshBlock(long.MaxValue), // 越 0001–9999 合法域。
            pollTimeUnixSeconds: 1_800_000_000);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
        Assert.NotNull(provider.LastError);
        Assert.Contains("越域", provider.LastError);
    }

    [Fact]
    public void TryRead_WhenPollTimeInFutureWithinTolerance_Fresh()
    {
        // t14f 必修-2②：poll_time 超前 8h（本地纪元秒场景）在 24h 容差内 → 钳 0 龄期，判新鲜。
        // 此场景必须不发生通路永不启用（温度照旧 n/a）。
        var baseUnix = 1_800_000_000L;
        var clockNow = baseUnix + 30;
        var pollTime = clockNow + 8 * 3600; // 超前 8h
        var source = new FakeHwInfoSharedMemorySource { Bytes = FreshBlock(pollTime) };
        var clock = new FakeClock { Now = DateTimeOffset.FromUnixTimeSeconds(clockNow) };
        var provider = new HwInfoTelemetryProvider(
            source,
            new HwInfoFreshness(TimeSpan.FromSeconds(60)),
            () => clock.Now);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
    }

    [Fact]
    public void TryRead_WhenPollTimeFarFuture_Rejected()
    {
        // t14f 必修-2②：poll_time 超前 25h 超 24h 容差 → 拒收『龄期不可信』。
        var baseUnix = 1_800_000_000L;
        var clockNow = baseUnix + 30;
        var pollTime = clockNow + 25 * 3600; // 超前 25h
        var source = new FakeHwInfoSharedMemorySource { Bytes = FreshBlock(pollTime) };
        var clock = new FakeClock { Now = DateTimeOffset.FromUnixTimeSeconds(clockNow) };
        var provider = new HwInfoTelemetryProvider(
            source,
            new HwInfoFreshness(TimeSpan.FromSeconds(60)),
            () => clock.Now);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
        Assert.NotNull(provider.LastError);
        Assert.Contains("龄期", provider.LastError);
    }

    // ===== t14 OCR 必修：语义映射按传感器名含 CPU 过滤（防非 CPU 传感器污染温度/功耗/降频）=====

    private static HwInfoBlockBuilder.SensorSpec CpuSensor
        => new(11, 0, "CPU [#0]: Intel Core", "CPU");

    private static HwInfoBlockBuilder.SensorSpec GpuSensor
        => new(21, 0, "GPU [#0]: NVIDIA GeForce", "GPU");

    [Fact]
    public void TryRead_GpuPackageTemperatureFirst_DoesNotLockLowTemperature()
    {
        // 非 CPU「…Package」经 ??= 先到先得会锁低温 → 该强冷不强冷（漏触发安全风险）。
        var block = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            sensors: new[] { GpuSensor, CpuSensor },
            readings: new[]
            {
                Reading(1, "GPU Package", "GPU Package", 30.0, "°C", sensorIndex: 0),
                Reading(1, "CPU Package", "Package", 55.0, "°C", sensorIndex: 1),
            });
        var (provider, _, _) = Create(block, pollTimeUnixSeconds: 1_800_000_000);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(55.0, snapshot!.CpuPackageTemperatureCelsius);
        Assert.Equal(55.0, snapshot.EffectiveTemperatureCelsius);
    }

    [Fact]
    public void TryRead_WithOnlyNonCpuSensors_ReturnsFalse()
    {
        // HWiNFO 返回全传感器：仅 GPU/主板读数不得出快照（污染方向）。
        var block = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            sensors: new[] { GpuSensor },
            readings: new[]
            {
                Reading(1, "GPU Core", "Core", 95.0, "°C", sensorIndex: 0),
                Reading(5, "GPU Package Power", "Package Power", 300.0, "W", sensorIndex: 0),
                Reading(7, "GPU Total", "Total", 88.0, "%", sensorIndex: 0),
            });
        var (provider, _, _) = Create(block, pollTimeUnixSeconds: 1_800_000_000);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
    }

    [Fact]
    public void TryRead_GpuCoreAndPowerAndThrottling_DoNotPolluteCpuMetrics()
    {
        // GPU「Core」抬污染 MaxCore、「Package Power」污染功耗、「Throttling」污染降频标志。
        var block = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            sensors: new[] { GpuSensor, CpuSensor },
            readings: new[]
            {
                Reading(1, "CPU Core #0", "Core #0", 66.0, "°C", sensorIndex: 1),
                Reading(1, "GPU Core", "Core", 95.0, "°C", sensorIndex: 0),
                Reading(5, "GPU Package Power", "Package Power", 300.0, "W", sensorIndex: 0),
                Reading(7, "GPU Thermal Throttling", "Throttling", 1.0, "", sensorIndex: 0),
            });
        var (provider, _, _) = Create(block, pollTimeUnixSeconds: 1_800_000_000);

        Assert.True(provider.TryRead(out var snapshot));
        Assert.NotNull(snapshot);
        Assert.Equal(66.0, snapshot!.MaxCoreTemperatureCelsius);
        Assert.Null(snapshot.PackagePowerWatts);
        Assert.False(snapshot.IsThermalThrottling);
    }

    [Fact]
    public void TryRead_WithOutOfRangeSensorIndex_SkipsReading()
    {
        // SensorIndex 越界（损坏数据）保守丢弃：宁可漏读走降级兜底，不得错读。
        var block = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            sensors: new[] { CpuSensor },
            readings: new[]
            {
                Reading(1, "CPU Package", "Package", 55.0, "°C", sensorIndex: 7),
            });
        var (provider, _, _) = Create(block, pollTimeUnixSeconds: 1_800_000_000);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
    }
}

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
        uint type, string labelOrig, string labelUser, double value, string unit = "")
        => new(type, 0, 1, labelOrig, labelUser, unit, value);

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
    public void TryRead_WhenPollTimeInFuture_NegativeAge_NotFresh()
    {
        // 负龄期（时钟回拨/不可信）不判新鲜，直接 false 留痕：
        // 块内 PollTime 比 now（基准+30s）再超前 60s → 龄期 -30s。
        var (provider, _, _) = Create(
            FreshBlock(1_800_000_060),
            pollTimeUnixSeconds: 1_800_000_000);

        Assert.False(provider.TryRead(out var snapshot));
        Assert.Null(snapshot);
        Assert.NotNull(provider.LastError);
        Assert.Contains("龄期", provider.LastError);
    }
}

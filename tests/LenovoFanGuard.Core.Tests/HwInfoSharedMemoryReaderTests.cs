using System.IO.MemoryMappedFiles;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// HwInfoSharedMemoryReader 一致性锁契约（评审必修回归）：OpenMutexW 必须带
/// MUTEX_MODIFY_STATE（否则 ReleaseMutex 永败→锁逐轮泄漏、HWiNFO 取不到锁停更）；
/// WAIT_ABANDONED 也算已锁定必须释放。用真实命名映射（本地回落名）+ 真实
/// Global 互斥体做端到端验证（跨线程 WaitOne(0) 探所有权，无 sleep）。
/// notCovered：Global 映射名主路径与撕裂复核需真 HWiNFO，实机人工核验。
/// </summary>
public sealed class HwInfoSharedMemoryReaderTests
{
    private const string MappingName = "HWiNFO_SENS_SM2"; // 读者 Global 打不开回落的本地名。
    private const string MutexName = @"Global\HWiNFO_SM2_MUTEX";

    private static MemoryMappedFile CreateMappingWithBlock()
    {
        var mapping = MemoryMappedFile.CreateOrOpen(MappingName, 4096);
        var block = HwInfoBlockBuilder.Build(
            pollTime: DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            readings: new[]
            {
                new HwInfoBlockBuilder.ReadingSpec(1, 0, 1, "CPU Package", "Package", "°C", 55.0),
            });
        using (var stream = mapping.CreateViewStream(0, block.Length))
        {
            stream.Write(block, 0, block.Length);
        }

        return mapping;
    }

    /// <summary>
    /// 取得互斥体；abandoned 也算取得（所有权已转让，.NET 以
    /// <see cref="AbandonedMutexException"/> 报告，不接住会崩掉整个 test host，
    /// 2026-12-19 v1.1.1 tag CI 即因此 abort）。viaAbandoned 区分取得方式。
    /// </summary>
    private static bool TryAcquire(Mutex mutex, int timeoutMilliseconds, out bool viaAbandoned)
    {
        try
        {
            viaAbandoned = false;
            return mutex.WaitOne(timeoutMilliseconds);
        }
        catch (AbandonedMutexException)
        {
            viaAbandoned = true;
            return true;
        }
    }

    /// <summary>跨线程探测互斥体是否已被释放（所有权是线程级，同线程重入会掩盖泄漏）。</summary>
    private static (bool Acquired, bool ViaAbandoned) AcquiredFromOtherThread(Mutex mutex)
    {
        var acquired = false;
        var viaAbandoned = false;
        var thread = new Thread(() =>
        {
            acquired = TryAcquire(mutex, 0, out viaAbandoned);
            if (acquired)
            {
                mutex.ReleaseMutex();
            }
        });
        thread.Start();
        thread.Join();
        return (acquired, viaAbandoned);
    }

    [Fact]
    public void TryReadBytes_AcquiresConsistencyLock_AndReleasesIt()
    {
        // 旧实现 OpenMutexW 仅 SYNCHRONIZE：ReleaseMutex 缺 MUTEX_MODIFY_STATE 永败、
        // 返回值被吞 → 锁不释放、递归计数逐轮增长，HWiNFO 自身取不到锁→更新冻结。
        using var mapping = CreateMappingWithBlock();
        using var probe = new Mutex(false, MutexName);

        var reader = new HwInfoSharedMemoryReader();
        Assert.True(reader.TryReadBytes(out var bytes));
        Assert.True(bytes.Length >= HwInfoSharedMemoryLayout.HeaderSize);

        Assert.True(AcquiredFromOtherThread(probe).Acquired); // 读者必须已释放。
    }

    [Fact]
    public void TryReadBytes_WhenMutexAbandoned_TreatsAsLocked_AndReleases()
    {
        // WAIT_ABANDONED 也判已锁定：持锁线程死亡后所有权转给读者，不释放即泄漏。
        // holder 退出后 abandoned 的可见时机与读者零超时等待有竞态：读者可能先
        // 超时走无锁读、abandoned 随后才对 probe 可见。故有界重试整个场景，只认
        // “probe 正常取得（非 abandoned）”为读者已消费 abandoned 并释放的证据；
        // 读者真泄漏时 probe 恒为 false，重试耗尽后断言失败，不会误绿。
        using var mapping = CreateMappingWithBlock();
        using var probe = new Mutex(false, MutexName);
        var reader = new HwInfoSharedMemoryReader();

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var holder = new Mutex(false, MutexName);
            var holderAcquired = false;
            var holderThread = new Thread(() =>
                holderAcquired = TryAcquire(holder, 5000, out _)); // 取锁后线程退出→abandon。
            holderThread.Start();
            Assert.True(holderThread.Join(6000), "holder 线程未在时限内退出");
            Assert.True(holderAcquired, "holder 未能取得互斥体，abandoned 场景未建立");

            Assert.True(reader.TryReadBytes(out _));

            var (acquired, viaAbandoned) = AcquiredFromOtherThread(probe);
            GC.KeepAlive(holder);
            if (acquired && !viaAbandoned)
            {
                return;
            }
        }

        Assert.Fail("读者未在重试内消费 abandoned 锁并释放（或锁被泄漏）");
    }
}

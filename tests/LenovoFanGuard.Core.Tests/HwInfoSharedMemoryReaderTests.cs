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

    /// <summary>跨线程探测互斥体是否已被释放（所有权是线程级，同线程重入会掩盖泄漏）。</summary>
    private static bool AcquiredFromOtherThread(Mutex mutex)
    {
        var acquired = false;
        var thread = new Thread(() =>
        {
            acquired = mutex.WaitOne(0);
            if (acquired)
            {
                mutex.ReleaseMutex();
            }
        });
        thread.Start();
        thread.Join();
        return acquired;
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

        Assert.True(AcquiredFromOtherThread(probe)); // 读者必须已释放。
    }

    [Fact]
    public void TryReadBytes_WhenMutexAbandoned_TreatsAsLocked_AndReleases()
    {
        // WAIT_ABANDONED 也判已锁定：持锁线程死亡后所有权转给读者，不释放即泄漏。
        using var mapping = CreateMappingWithBlock();
        using var probe = new Mutex(false, MutexName);

        var holder = new Mutex(false, MutexName);
        var holderThread = new Thread(() => holder.WaitOne()); // 取锁后线程退出→abandon。
        holderThread.Start();
        holderThread.Join();

        var reader = new HwInfoSharedMemoryReader();
        Assert.True(reader.TryReadBytes(out _));

        Assert.True(AcquiredFromOtherThread(probe)); // 读者拿到 abandoned 所有权后必须释放。
        GC.KeepAlive(holder);
    }
}

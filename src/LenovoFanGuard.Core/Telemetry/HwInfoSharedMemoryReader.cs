using System.Runtime.InteropServices;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>HWiNFO 共享内存原始字节源（可 Mock），由 <see cref="HwInfoTelemetryProvider"/> 消费。</summary>
public interface IHwInfoSharedMemorySource : IDisposable
{
    /// <summary>
    /// 读取一次共享内存原始字节副本；HWiNFO 未运行/映射不存在/撕裂读返回 false，不抛。
    /// 必须单次有界完成（不 sleep、不轮询等 HWiNFO 出现）。
    /// </summary>
    bool TryReadBytes(out byte[] bytes);
}

/// <summary>
/// HWiNFO 共享内存读取器（纯 P/Invoke，零 NuGet）：映射名 Global\HWiNFO_SENS_SM2 打不开
/// 回落本地名 HWiNFO_SENS_SM2；互斥体 Global\HWiNFO_SM2_MUTEX 仅作一致性锁，拿不到锁
/// 允许无锁只读（HWiNFO 提权建锁场景，参考实现即如此）。复制字节后再读一次 44B 头做
/// 撕裂复核（不一致即本轮放弃，防复制中途 HWiNFO 重发布）。
/// notCovered：构建机未装/未跑 HWiNFO，真实映射打开/互斥体/撕裂路径仅单测经
/// <see cref="IHwInfoSharedMemorySource"/> seam 覆盖，实机通路待人工核验。
/// </summary>
public sealed class HwInfoSharedMemoryReader : IHwInfoSharedMemorySource
{
    private const string GlobalMappingName = @"Global\HWiNFO_SENS_SM2";
    private const string LocalMappingName = "HWiNFO_SENS_SM2";
    private const string MutexName = @"Global\HWiNFO_SM2_MUTEX";

    private const uint FileMapRead = 0x0004;
    private const uint Synchronize = 0x00100000;

    /// <summary>ReleaseMutex 需要 MUTEX_MODIFY_STATE：仅 SYNCHRONIZE 打开的句柄释放必败（评审必修）。</summary>
    private const uint MutexModifyState = 0x0001;

    private const uint WaitObject0 = 0x00000000;

    /// <summary>持锁线程死亡后的所有权转让：拿到也算已锁定，必须释放（评审必修）。</summary>
    private const uint WaitAbandoned = 0x00000080;

    /// <summary>防御性上限：真实 HWiNFO 块为 KB 级，超限按损坏处理。</summary>
    private const int MaxMappingBytes = 16 * 1024 * 1024;

    public bool TryReadBytes(out byte[] bytes)
    {
        bytes = Array.Empty<byte>();

        // 单次有界：每个句柄只尝试固定次数，不轮询等 HWiNFO 出现。
        var mapping = OpenFileMappingW(FileMapRead, false, GlobalMappingName);
        if (mapping == IntPtr.Zero)
        {
            mapping = OpenFileMappingW(FileMapRead, false, LocalMappingName);
        }

        if (mapping == IntPtr.Zero)
        {
            // HWiNFO 未运行/无权限：立即 false 走兜底，不抛。
            return false;
        }

        var view = IntPtr.Zero;
        var mutex = IntPtr.Zero;
        var locked = false;
        try
        {
            view = MapViewOfFile(mapping, FileMapRead, 0, 0, UIntPtr.Zero);
            if (view == IntPtr.Zero)
            {
                return false;
            }

            // 一致性锁：拿不到（未建/被占用/权限）允许无锁只读。句柄必须带
            // MUTEX_MODIFY_STATE，否则 finally 的 ReleaseMutex 缺权限永败、锁逐轮泄漏，
            // HWiNFO 自身取不到锁→共享内存停更（评审必修）。
            mutex = OpenMutexW(Synchronize | MutexModifyState, false, MutexName);
            if (mutex != IntPtr.Zero)
            {
                var waitResult = WaitForSingleObject(mutex, 0);
                locked = waitResult == WaitObject0 || waitResult == WaitAbandoned;
            }

            if (!TryGetViewSize(view, out var viewSize) || viewSize < HwInfoSharedMemoryLayout.HeaderSize)
            {
                return false;
            }

            var copyLength = (int)Math.Min(viewSize, MaxMappingBytes);
            var copy = new byte[copyLength];
            Marshal.Copy(view, copy, 0, copyLength);

            // 复制后 header 复核：视图头与复制体头不一致 = 撕裂读，本轮放弃。
            var headerRecheck = new byte[HwInfoSharedMemoryLayout.HeaderSize];
            Marshal.Copy(view, headerRecheck, 0, headerRecheck.Length);
            if (!copy.AsSpan(0, HwInfoSharedMemoryLayout.HeaderSize).SequenceEqual(headerRecheck))
            {
                return false;
            }

            bytes = copy;
            return true;
        }
        catch
        {
            // P/Invoke 层意外（句柄/内存类错误）按不可用降级，不抛。
            bytes = Array.Empty<byte>();
            return false;
        }
        finally
        {
            if (locked)
            {
                // 释放返回值不得静默吞掉（评审必修）：失败即锁泄漏，Trace 留痕可查证。
                if (!ReleaseMutex(mutex))
                {
                    System.Diagnostics.Trace.WriteLine(
                        "[LenovoFanGuard] HwInfoSharedMemoryReader: ReleaseMutex 失败（一致性锁泄漏）");
                }
            }

            if (mutex != IntPtr.Zero)
            {
                CloseHandle(mutex);
            }

            if (view != IntPtr.Zero)
            {
                UnmapViewOfFile(view);
            }

            CloseHandle(mapping);
        }
    }

    /// <summary>每读即开即关，无常驻句柄。</summary>
    public void Dispose()
    {
    }

    private static bool TryGetViewSize(IntPtr view, out int size)
    {
        size = 0;
        var queryResult = VirtualQuery(view, out var info, (UIntPtr)Marshal.SizeOf<MEMORY_BASIC_INFORMATION>());
        if (queryResult == UIntPtr.Zero)
        {
            return false;
        }

        var regionSize = info.RegionSize.ToUInt64();
        if (regionSize < HwInfoSharedMemoryLayout.HeaderSize)
        {
            return false;
        }

        size = (int)Math.Min(regionSize, (ulong)MaxMappingBytes);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public UIntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenFileMappingW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(
        IntPtr hFileMappingObject,
        uint dwDesiredAccess,
        uint dwFileOffsetHigh,
        uint dwFileOffsetLow,
        UIntPtr dwNumberOfBytesToMap);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenMutexW(uint dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReleaseMutex(IntPtr hMutex);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern UIntPtr VirtualQuery(
        IntPtr lpAddress,
        out MEMORY_BASIC_INFORMATION lpBuffer,
        UIntPtr dwLength);
}

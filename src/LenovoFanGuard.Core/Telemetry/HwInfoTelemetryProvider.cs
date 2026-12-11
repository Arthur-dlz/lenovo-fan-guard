using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// HWiNFO 共享内存遥测（第二档真实温度源）：LHM 给不出有限温度时按三级降级链启用。
/// 共享内存不存在/HWiNFO 未运行/停更/解析失败 → TryRead 立即 false 走兜底，不抛异常；
/// 单次 TryRead 有界完成（内存映射无网络/磁盘 IO，禁止 sleep 轮询等 HWiNFO 出现）。
/// 12h 停更防冻结见 <see cref="HwInfoFreshness"/>：冻结旧值严禁当新鲜温度参与强冷触发。
/// </summary>
public sealed class HwInfoTelemetryProvider : ITelemetryProvider, IDisposable
{
    private readonly IHwInfoSharedMemorySource _source;
    private readonly HwInfoFreshness _freshness;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly object _gate = new();

    private byte[]? _previousBytes;
    private bool _disposed;

    /// <summary>最近一次失败原因（诊断留痕；成功不清除，供 UI『传感器状态』/诊断查证）。</summary>
    public string? LastError { get; private set; }

    public HwInfoTelemetryProvider()
        : this(new HwInfoSharedMemoryReader())
    {
    }

    public HwInfoTelemetryProvider(IHwInfoSharedMemorySource source)
        : this(source, new HwInfoFreshness(), () => DateTimeOffset.UtcNow)
    {
    }

    public HwInfoTelemetryProvider(
        IHwInfoSharedMemorySource source,
        HwInfoFreshness freshness,
        Func<DateTimeOffset> utcNow)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(freshness);
        ArgumentNullException.ThrowIfNull(utcNow);
        _source = source;
        _freshness = freshness;
        _utcNow = utcNow;
    }

    public bool TryRead([NotNullWhen(true)] out TelemetrySnapshot? snapshot)
    {
        snapshot = null;
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            try
            {
                if (!_source.TryReadBytes(out var bytes) || bytes.Length < HwInfoSharedMemoryLayout.HeaderSize)
                {
                    return Fail("共享内存不可用（HWiNFO 未运行或映射不存在）");
                }

                if (!HwInfoSharedMemoryParser.TryParse(bytes, out var data) || data is null)
                {
                    return Fail("共享内存解析失败（签名/版本/越界）");
                }

                var bytesUnchanged = _previousBytes is { } previous
                                     && previous.AsSpan().SequenceEqual(bytes);
                _previousBytes = bytes;

                if (!_freshness.IsFresh(
                        data.PollTimeValid, data.PollTime, bytesUnchanged, _utcNow(), out var staleReason))
                {
                    return Fail(staleReason ?? "HWiNFO 停更");
                }

                // 语义映射全 miss → false 不出全 null 快照（对齐 LibreHardwareTelemetryProvider 契约）。
                // 传入 Sensors：映射按传感器名含 CPU 过滤，防 GPU/主板读数污染温度/功耗/降频。
                var mapped = HwInfoReadingMapper.TryMap(data.Sensors, data.Readings, TelemetrySource.HwInfo);
                if (mapped is null)
                {
                    return Fail("语义映射全 miss（无 Package/Core/Total 等命中）");
                }

                snapshot = mapped;
                return true;
            }
            catch
            {
                // 契约：不可用返回 false，不阻塞 UI/策略——任何异常都不透传。
                snapshot = null;
                return false;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _source.Dispose();
        }
    }

    private bool Fail(string reason)
    {
        LastError = reason;
        Trace.WriteLine($"[LenovoFanGuard] HwInfoTelemetryProvider: {reason}");
        return false;
    }
}

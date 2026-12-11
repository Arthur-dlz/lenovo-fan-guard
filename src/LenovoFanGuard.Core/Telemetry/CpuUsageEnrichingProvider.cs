using System.Diagnostics.CodeAnalysis;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 占用率补齐包装器：仅对成功快照且 <see cref="TelemetrySnapshot.CpuUsagePercent"/> 为 null
/// 时用自持 <see cref="SystemTimesCpuUsageSampler"/> 补齐（阈值自动档的占用判定依赖它），
/// 不得覆盖已有值；inner.TryRead=false 原样 false 且不产快照——enricher 只补 null 不救败，
/// 保住 Tray 连续失败（3-strikes）判定。与 <see cref="SystemTimesTelemetryProvider"/>
/// 各持独立 sampler 实例（共用会一次链路推两次基线，占用率长期出不来）。
/// </summary>
public sealed class CpuUsageEnrichingProvider : ITelemetryProvider
{
    private readonly ITelemetryProvider _inner;
    private readonly SystemTimesCpuUsageSampler _sampler;

    public CpuUsageEnrichingProvider(ITelemetryProvider inner)
        : this(inner, new Win32SystemTimesSource())
    {
    }

    public CpuUsageEnrichingProvider(ITelemetryProvider inner, ISystemTimesSource usageSource)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(usageSource);
        _inner = inner;
        _sampler = new SystemTimesCpuUsageSampler(usageSource);
    }

    public bool TryRead([NotNullWhen(true)] out TelemetrySnapshot? snapshot)
    {
        if (!_inner.TryRead(out var innerSnapshot))
        {
            snapshot = null;
            return false;
        }

        if (innerSnapshot.CpuUsagePercent is null
            && _sampler.TryGetUsagePercent(out var usagePercent))
        {
            snapshot = innerSnapshot with { CpuUsagePercent = usagePercent };
            return true;
        }

        snapshot = innerSnapshot;
        return true;
    }
}

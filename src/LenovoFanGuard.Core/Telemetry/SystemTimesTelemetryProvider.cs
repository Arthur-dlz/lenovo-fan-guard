using System.Diagnostics.CodeAnalysis;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>基于 <c>GetSystemTimes</c> 的 CPU 占用率降级遥测源（温度/功耗不可用）。</summary>
public sealed class SystemTimesTelemetryProvider : ITelemetryProvider
{
    private readonly SystemTimesCpuUsageSampler _sampler;

    public SystemTimesTelemetryProvider() : this(new Win32SystemTimesSource())
    {
    }

    public SystemTimesTelemetryProvider(ISystemTimesSource source)
    {
        _sampler = new SystemTimesCpuUsageSampler(source);
    }

    public bool TryRead([NotNullWhen(true)] out TelemetrySnapshot? snapshot)
    {
        snapshot = null;
        try
        {
            if (_sampler.TryGetUsagePercent(out var usagePercent))
            {
                snapshot = new TelemetrySnapshot(
                    CpuPackageTemperatureCelsius: null,
                    MaxCoreTemperatureCelsius: null,
                    PackagePowerWatts: null,
                    CpuUsagePercent: usagePercent,
                    IsThermalThrottling: false,
                    Source: TelemetrySource.SystemTimesFallback);
                return true;
            }

            return false;
        }
        catch
        {
            // 契约：不可用返回 false，不阻塞 UI——不透传 sampler/source 异常。
            snapshot = null;
            return false;
        }
    }
}

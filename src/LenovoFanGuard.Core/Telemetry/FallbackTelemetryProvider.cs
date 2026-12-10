using System.Diagnostics.CodeAnalysis;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 主/备遥测选择器：主提供者给出可用温度时原样返回主快照（保留功耗/降频，不合并）；
/// 否则整体切到降级快照；两者都不可用返回 false。
/// </summary>
public sealed class FallbackTelemetryProvider : ITelemetryProvider
{
    private readonly ITelemetryProvider _primary;
    private readonly ITelemetryProvider _fallback;

    public FallbackTelemetryProvider(ITelemetryProvider primary, ITelemetryProvider fallback)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(fallback);
        _primary = primary;
        _fallback = fallback;
    }

    public bool TryRead([NotNullWhen(true)] out TelemetrySnapshot? snapshot)
    {
        if (_primary.TryRead(out var primarySnapshot) &&
            (IsFinite(primarySnapshot.CpuPackageTemperatureCelsius) ||
             IsFinite(primarySnapshot.MaxCoreTemperatureCelsius)))
        {
            snapshot = primarySnapshot;
            return true;
        }

        if (_fallback.TryRead(out var fallbackSnapshot))
        {
            snapshot = fallbackSnapshot;
            return true;
        }

        snapshot = null;
        return false;
    }

    private static bool IsFinite(double? value) => value is { } v && double.IsFinite(v);
}

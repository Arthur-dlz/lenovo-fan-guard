namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// LibreHardwareMonitorLib 遥测骨架（需管理员权限）。真硬件接入在 t5：
/// 当前 <see cref="TryRead"/> 始终返回 false，由 <see cref="FallbackTelemetryProvider"/>
/// 切到 GetSystemTimes CPU 占用率兜底。
/// </summary>
public sealed class LibreHardwareTelemetryProvider : ITelemetryProvider
{
    public bool TryRead(out TelemetrySnapshot snapshot)
    {
        snapshot = default!;
        return false;
    }
}

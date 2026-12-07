namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 遥测提供者契约。实现见蓝图 Phase 2 的 <c>LibreHardwareTelemetryProvider</c>；
/// 传感器不可用时应返回 false，由策略层走安全兜底而不是抛异常阻塞 UI。
/// </summary>
public interface ITelemetryProvider
{
    /// <summary>读取一次遥测；传感器不可用时返回 false。</summary>
    bool TryRead(out TelemetrySnapshot snapshot);
}

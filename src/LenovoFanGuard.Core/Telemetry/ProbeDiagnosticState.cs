namespace LenovoFanGuard.Core.Telemetry;

/// <summary>LibreHardwareMonitor 探针诊断状态（纯数据契约，供 CLI/UI 生成可操作指引）。</summary>
public enum ProbeDiagnosticState
{
    Ok,
    PawnIoMissing,
    InsufficientPrivileges,
    NoTemperatureSensors,
    OpenFailed,
}

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>LibreHardwareMonitor 传感器类别（只保留遥测关心的三类，其余归 Other）。</summary>
public enum LibreHardwareSensorKind
{
    Temperature,
    Power,
    Load,
    Other,
}

/// <summary>一条传感器读数；Value 为该类别下 LHM 的原始值（温度 °C、功耗 W、占用 %）。</summary>
public sealed record LibreHardwareSensorReading(string Name, LibreHardwareSensorKind Kind, double? Value);

/// <summary>LibreHardwareMonitor 探针（可 Mock），由 <see cref="LibreHardwareTelemetryProvider"/> 消费。</summary>
public interface ILibreHardwareProbe : IDisposable
{
    /// <summary>最近一次失败的诊断留痕（类型+消息+HRESULT/Win32 码）；成功不清除，可为 null。</summary>
    string? LastError { get; }

    /// <summary>当前探针诊断状态；默认 Ok（兼容只关注 LastError 的既有实现/测试替身）。</summary>
    ProbeDiagnosticState DiagnosticState => ProbeDiagnosticState.Ok;

    /// <summary>读取当前 CPU 传感器快照；无可用数据或读取失败返回 false。</summary>
    bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings);
}

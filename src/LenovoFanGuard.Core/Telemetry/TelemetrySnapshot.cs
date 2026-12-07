namespace LenovoFanGuard.Core.Telemetry;

/// <summary>遥测来源，决定数据可信度与降级路径（补充约束 §3）。</summary>
public enum TelemetrySource
{
    /// <summary>LibreHardwareMonitorLib（需管理员）：真实 CPU 封装/核心温度、功耗、降频。</summary>
    LibreHardwareMonitor = 0,

    /// <summary>ACPI 主板热区（普通权限，仅环境温度，不能作为 CPU 触发依据）。</summary>
    AcpiThermalZone = 1,

    /// <summary>GetSystemTimes CPU 占用率降级路径（无管理员时的兜底触发）。</summary>
    SystemTimesFallback = 2,
}

/// <summary>一次遥测快照（蓝图 §3.1 数据项）。</summary>
public sealed record TelemetrySnapshot(
    double? CpuPackageTemperatureCelsius,
    double? MaxCoreTemperatureCelsius,
    double? PackagePowerWatts,
    double? CpuUsagePercent,
    bool IsThermalThrottling,
    TelemetrySource Source);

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

    /// <summary>HWiNFO 共享内存（Global\HWiNFO_SENS_SM2）：LHM 不可用时的第二档真实温度/功耗/占用源。</summary>
    HwInfo = 3,
}

/// <summary>一次遥测快照（蓝图 §3.1 数据项）。</summary>
public sealed record TelemetrySnapshot(
    double? CpuPackageTemperatureCelsius,
    double? MaxCoreTemperatureCelsius,
    double? PackagePowerWatts,
    double? CpuUsagePercent,
    bool IsThermalThrottling,
    TelemetrySource Source)
{
    /// <summary>
    /// 有效温度（°C）：过滤 NaN/±∞ 后取 Package/MaxCore 的最大者；两者都无效返回 null，
    /// 表示温度不可用——调用方应按既有「无温度」路径处理（占用率兜底或中性），
    /// 不得把非有限读数当成有效的中性值。
    /// </summary>
    public double? EffectiveTemperatureCelsius
    {
        get
        {
            var package = CpuPackageTemperatureCelsius is { } p && double.IsFinite(p)
                ? p
                : (double?)null;
            var maxCore = MaxCoreTemperatureCelsius is { } m && double.IsFinite(m)
                ? m
                : (double?)null;

            if (package is null)
            {
                return maxCore;
            }

            if (maxCore is null)
            {
                return package;
            }

            return Math.Max(package.Value, maxCore.Value);
        }
    }
}

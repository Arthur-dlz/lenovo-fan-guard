namespace LenovoFanGuard.Core.Diagnostics;

/// <summary>
/// 运行时诊断日志单条记录（JSONL，UTF-8 无 BOM）。
/// 仅包含脱敏的遥测与策略状态，不包含 PII、密钥或用户文件路径。
/// </summary>
/// <param name="TimestampUtc">采样时间戳（ISO-8601 UTC）。</param>
/// <param name="CpuPackageTempC">CPU 封装温度（°C）；不可用或非有限值为 null。</param>
/// <param name="MaxCoreTempC">最高核心温度（°C）；不可用或非有限值为 null。</param>
/// <param name="PackagePowerW">CPU 封装功耗（W）；不可用或非有限值为 null。</param>
/// <param name="CpuUsagePercent">CPU 占用率（%）；不可用或非有限值为 null。</param>
/// <param name="IsThermalThrottling">
/// 降频标志。<c>false</c> 仅表示当前没有上报值 &gt; 0 的降频传感器，不能证明硬件绝对未发生降频。
/// </param>
/// <param name="FanLevel">当前风扇档位名称。</param>
/// <param name="Mode">当前温控模式名称。</param>
/// <param name="SleepGuardActive">后台挂机护航（ES_DISPLAY_REQUIRED）是否激活。</param>
/// <param name="BlackoutTemporary">当前护航是否为纯黑护屏期间的临时护盾。</param>
/// <param name="TelemetrySource">遥测数据来源名称。</param>
/// <param name="ProbeDiagnosticState">探针诊断状态名称。</param>
public sealed record RuntimeLogEntry(
    DateTimeOffset TimestampUtc,
    double? CpuPackageTempC,
    double? MaxCoreTempC,
    double? PackagePowerW,
    double? CpuUsagePercent,
    bool IsThermalThrottling,
    string FanLevel,
    string Mode,
    bool SleepGuardActive,
    bool BlackoutTemporary,
    string TelemetrySource,
    string ProbeDiagnosticState);

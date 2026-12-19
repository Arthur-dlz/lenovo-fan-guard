using System.Diagnostics.CodeAnalysis;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// LibreHardwareMonitorLib 遥测（需管理员权限）。经 <see cref="ILibreHardwareProbe"/> seam 读取
/// 传感器并映射为统一快照；无可用数据或任何异常时返回 false，由
/// <see cref="FallbackTelemetryProvider"/> 切到 GetSystemTimes 占用率兜底。
/// </summary>
public sealed class LibreHardwareTelemetryProvider : ITelemetryProvider, IDisposable
{
    private readonly ILibreHardwareProbe _probe;
    private bool _disposed;

    public LibreHardwareTelemetryProvider() : this(new LibreHardwareProbe())
    {
    }

    public LibreHardwareTelemetryProvider(ILibreHardwareProbe probe)
    {
        ArgumentNullException.ThrowIfNull(probe);
        _probe = probe;
    }

    /// <summary>探针失败诊断留痕透传（D-1）：UI『传感器状态』尾注可查。</summary>
    public string? LastError => _probe.LastError;

    /// <summary>探针诊断状态透传（t15）：供 CLI/UI 展示可操作指引。</summary>
    public ProbeDiagnosticState DiagnosticState => _probe.DiagnosticState;

    public bool TryRead([NotNullWhen(true)] out TelemetrySnapshot? snapshot)
    {
        snapshot = null;
        if (_disposed)
        {
            return false;
        }

        try
        {
            if (!_probe.TryRead(out var readings))
            {
                return false;
            }

            double? packageTemperature = null;
            double? coreMaxSensor = null;
            double? perCoreMax = null;
            double? packagePower = null;
            double? cpuTotalLoad = null;
            var throttling = false;

            foreach (var reading in readings)
            {
                // 传感器值无有限性检查：NaN/∞ 首读数既入库又挡掉后续有效读数（??= 首值即锁）。
                // 与 TelemetrySnapshot.EffectiveTemperatureCelsius 滤 NaN/±∞ 语义对齐。
                if (reading.Value is { } rawValue && !double.IsFinite(rawValue))
                {
                    continue;
                }

                switch (reading.Kind)
                {
                    case LibreHardwareSensorKind.Temperature:
                        if (Contains(reading.Name, "CPU Package"))
                        {
                            packageTemperature ??= reading.Value;
                        }
                        else if (Contains(reading.Name, "Core Max"))
                        {
                            coreMaxSensor ??= reading.Value;
                        }
                        else if (IsPerCoreTemperatureSensor(reading.Name)
                                 && reading.Value is { } coreValue
                                 && (perCoreMax is null || coreValue > perCoreMax.Value))
                        {
                            perCoreMax = coreValue;
                        }

                        break;

                    case LibreHardwareSensorKind.Power:
                        if (Contains(reading.Name, "CPU Package"))
                        {
                            packagePower ??= reading.Value;
                        }

                        break;

                    case LibreHardwareSensorKind.Load:
                        if (Contains(reading.Name, "CPU Total"))
                        {
                            cpuTotalLoad ??= reading.Value;
                        }

                        break;
                }

                // LHM 没有通用 CPU 降频传感器；仅在名字含 Throttling 且值 > 0 时置真，
                // 否则保持 false（真实降频状态记为 notCovered，不推断）。
                if (reading.Value is > 0 && Contains(reading.Name, "Throttling"))
                {
                    throttling = true;
                }
            }

            var maxCoreTemperature = coreMaxSensor ?? perCoreMax;
            if (packageTemperature is null && maxCoreTemperature is null
                && packagePower is null && cpuTotalLoad is null)
            {
                return false;
            }

            snapshot = new TelemetrySnapshot(
                packageTemperature,
                maxCoreTemperature,
                packagePower,
                cpuTotalLoad,
                throttling,
                TelemetrySource.LibreHardwareMonitor);
            return true;
        }
        catch
        {
            snapshot = null;
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _probe.Dispose();
    }

    internal static bool IsMappedCpuTemperatureSensor(string name)
        => Contains(name, "CPU Package")
           || Contains(name, "Core Max")
           || IsPerCoreTemperatureSensor(name);

    private static bool IsPerCoreTemperatureSensor(string name)
        => Contains(name, "CPU Core #")
           && !Contains(name, "Distance")
           && !Contains(name, "Average");

    private static bool Contains(string name, string token)
        => name.Contains(token, StringComparison.OrdinalIgnoreCase);
}

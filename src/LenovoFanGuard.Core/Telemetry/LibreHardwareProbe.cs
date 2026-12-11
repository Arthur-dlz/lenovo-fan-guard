using LibreHardwareMonitor.Hardware;
using LhmHardware = LibreHardwareMonitor.Hardware.IHardware;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 真实 LibreHardwareMonitorLib 探针（需管理员权限）。构造失败（无权限/库缺失）时静默降为
/// 不可用，由 <see cref="FallbackTelemetryProvider"/> 走 GetSystemTimes 占用率兜底。
/// </summary>
public sealed class LibreHardwareProbe : ILibreHardwareProbe
{
    /// <summary>TryRead 与 Dispose 竞态闸门：遥测 Task.Run 后台线程与退出 Dispose 不得踩已释放句柄。</summary>
    private readonly object _gate = new();
    private readonly ProbeFailureRecorder _failures = new();

    private Computer? _computer;
    private bool _disposed;

    /// <summary>最近一次失败的诊断留痕（D-1：构造/TryRead 的 catch 不再裸吞，可查）。</summary>
    public string? LastError => _failures.LastError;

    public LibreHardwareProbe()
    {
        try
        {
            _computer = new Computer { IsCpuEnabled = true };
            _computer.Open();
        }
        catch (Exception ex)
        {
            // D-1：记录失败原因（异常类型+消息+HRESULT/Win32 码）后仍降为不可用（失败即降级契约不变）。
            _failures.Record(ex);
            _computer = null;
        }
    }

    public bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings)
    {
        lock (_gate)
        {
            readings = Array.Empty<LibreHardwareSensorReading>();
            if (_disposed || _computer is null)
            {
                return false;
            }

            try
            {
                var list = new List<LibreHardwareSensorReading>();
                foreach (var hardware in _computer.Hardware)
                {
                    if (hardware.HardwareType != HardwareType.Cpu)
                    {
                        continue;
                    }

                    hardware.Update();
                    foreach (var subHardware in hardware.SubHardware)
                    {
                        subHardware.Update();
                        AddSensors(subHardware, list);
                    }

                    AddSensors(hardware, list);
                }

                readings = list;
                return list.Count > 0;
            }
            catch (Exception ex)
            {
                // D-1：失败被记录且返回 false（失败即降级），不再裸吞。
                readings = Array.Empty<LibreHardwareSensorReading>();
                return _failures.Record(ex);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _computer?.Close();
            }
            catch
            {
                // best-effort：关闭失败不影响释放语义。
            }

            _computer = null;
        }
    }

    private static void AddSensors(LhmHardware hardware, List<LibreHardwareSensorReading> list)
    {
        foreach (var sensor in hardware.Sensors)
        {
            var kind = sensor.SensorType switch
            {
                SensorType.Temperature => LibreHardwareSensorKind.Temperature,
                SensorType.Power => LibreHardwareSensorKind.Power,
                SensorType.Load => LibreHardwareSensorKind.Load,
                _ => LibreHardwareSensorKind.Other,
            };

            list.Add(new LibreHardwareSensorReading(
                sensor.Name,
                kind,
                sensor.Value is float value ? value : (double?)null));
        }
    }
}

using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;
using LhmHardware = LibreHardwareMonitor.Hardware.IHardware;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 真实 LibreHardwareMonitorLib 探针（需管理员权限与 PawnIO 驱动）。构造失败（缺驱动/无权限/库缺失）时
/// 记录 <see cref="DiagnosticState"/> 与 <see cref="LastError"/> 并降为不可用，由
/// <see cref="FallbackTelemetryProvider"/> 走 HWiNFO / GetSystemTimes 兜底。
/// </summary>
public sealed class LibreHardwareProbe : ILibreHardwareProbe
{
    /// <summary>TryRead 与 Dispose 竞态闸门：遥测 Task.Run 后台线程与退出 Dispose 不得踩已释放句柄。</summary>
    private readonly object _gate = new();
    private readonly ProbeFailureRecorder _failures = new();
    private readonly Func<IReadOnlyList<LibreHardwareSensorReading>> _readSensors;

    private Computer? _computer;
    private bool _opened;
    private bool _disposed;
    private int _diagnosticState;

    /// <summary>最近一次失败的诊断留痕（D-1：构造/TryRead 的 catch 不再裸吞，可查）。</summary>
    public string? LastError => _failures.LastError;

    /// <summary>当前探针诊断状态（缺失 PawnIO / 无管理员权限 / 打开失败 / 无有效温度 / 正常）。</summary>
    public ProbeDiagnosticState DiagnosticState => (ProbeDiagnosticState)Volatile.Read(ref _diagnosticState);

    public LibreHardwareProbe()
    {
        _readSensors = ReadDefaultSensors;
        Initialize(
            isPawnIoInstalled: () => PawnIo.IsInstalled,
            isElevated: IsProcessElevated,
            open: OpenDefaultComputer);
    }

    internal LibreHardwareProbe(
        Func<bool> isPawnIoInstalled,
        Func<bool> isElevated,
        Action open,
        Func<IReadOnlyList<LibreHardwareSensorReading>> readSensors)
    {
        ArgumentNullException.ThrowIfNull(isPawnIoInstalled);
        ArgumentNullException.ThrowIfNull(isElevated);
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(readSensors);

        _readSensors = readSensors;
        Initialize(isPawnIoInstalled, isElevated, open);
    }

    private void Initialize(Func<bool> isPawnIoInstalled, Func<bool> isElevated, Action open)
    {
        try
        {
            if (!isPawnIoInstalled())
            {
                SetDiagnosticState(ProbeDiagnosticState.PawnIoMissing);
                return;
            }
        }
        catch (Exception ex)
        {
            _failures.Record(ex);
            SetDiagnosticState(ProbeDiagnosticState.OpenFailed);
            return;
        }

        try
        {
            if (!isElevated())
            {
                SetDiagnosticState(ProbeDiagnosticState.InsufficientPrivileges);
                return;
            }
        }
        catch (Exception ex)
        {
            _failures.Record(ex);
            SetDiagnosticState(ProbeDiagnosticState.OpenFailed);
            return;
        }

        try
        {
            open();
            _opened = true;
            SetDiagnosticState(ProbeDiagnosticState.NoTemperatureSensors);
        }
        catch (Exception ex)
        {
            // D-1：记录失败原因（异常类型+消息+HRESULT/Win32 码）后仍降为不可用（失败即降级契约不变）。
            _failures.Record(ex);
            try
            {
                _computer?.Close();
            }
            catch
            {
                // best-effort：Open 半初始化失败后的清理不影响降级语义。
            }

            _computer = null;
            _opened = false;
            SetDiagnosticState(ProbeDiagnosticState.OpenFailed);
        }
    }

    public bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings)
    {
        lock (_gate)
        {
            readings = Array.Empty<LibreHardwareSensorReading>();
            if (_disposed || !_opened)
            {
                return false;
            }

            try
            {
                var list = _readSensors();
                readings = list;
                SetDiagnosticState(HasFiniteTemperature(list)
                    ? ProbeDiagnosticState.Ok
                    : ProbeDiagnosticState.NoTemperatureSensors);
                return list.Count > 0;
            }
            catch (Exception ex)
            {
                // D-1：失败被记录且返回 false（失败即降级），不再裸吞。
                SetDiagnosticState(ProbeDiagnosticState.OpenFailed);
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
            _opened = false;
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

    private void OpenDefaultComputer()
    {
        _computer = new Computer { IsCpuEnabled = true };
        _computer.Open();
    }

    private IReadOnlyList<LibreHardwareSensorReading> ReadDefaultSensors()
    {
        if (_computer is null)
        {
            return Array.Empty<LibreHardwareSensorReading>();
        }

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

        return list;
    }

    private void SetDiagnosticState(ProbeDiagnosticState state)
        => Volatile.Write(ref _diagnosticState, (int)state);

    private static bool HasFiniteTemperature(IReadOnlyList<LibreHardwareSensorReading> readings)
    {
        foreach (var reading in readings)
        {
            if (reading.Kind == LibreHardwareSensorKind.Temperature
                && LibreHardwareTelemetryProvider.IsMappedCpuTemperatureSensor(reading.Name)
                && reading.Value is { } value
                && double.IsFinite(value))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsProcessElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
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

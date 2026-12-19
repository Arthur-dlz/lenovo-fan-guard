using System.ComponentModel;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// 探针异常留痕契约（D-1）：Describe 含异常类型+消息+HRESULT/Win32 错误码；
/// ProbeFailureRecorder『失败被记录且返回 false』；LibreHardwareTelemetryProvider 透传 LastError。
/// 真实 LibreHardwareProbe 构造失败注入点在无管理员/无 LHM 环境不可控 → notCovered（实机人工核验）。
/// </summary>
public sealed class ProbeErrorDiagnosticsTests
{
    [Fact]
    public void Describe_IncludesTypeName_Message_AndHResult()
    {
        var text = ProbeErrorDiagnostics.Describe(new InvalidOperationException("probe boom"));

        Assert.Contains("InvalidOperationException", text);
        Assert.Contains("probe boom", text);
        Assert.Contains("HResult", text);
    }

    [Fact]
    public void Describe_ForWin32Exception_IncludesNativeErrorCode()
    {
        var text = ProbeErrorDiagnostics.Describe(new Win32Exception(5, "access denied"));

        Assert.Contains("Win32Exception", text);
        Assert.Contains("access denied", text);
        Assert.Contains("5", text);
    }

    [Fact]
    public void Recorder_OnFailure_RecordsReason_AndReturnsFalse()
    {
        // 契约：失败被记录且返回 false（失败即降级行为契约不变）。
        var recorder = new ProbeFailureRecorder();

        var result = recorder.Record(new InvalidOperationException("open failed"));

        Assert.False(result);
        Assert.NotNull(recorder.LastError);
        Assert.Contains("InvalidOperationException", recorder.LastError);
        Assert.Contains("open failed", recorder.LastError);
    }

    private sealed class StubProbe : ILibreHardwareProbe
    {
        public string? LastError { get; set; }

        public bool TryRead(out IReadOnlyList<LibreHardwareSensorReading> readings)
        {
            readings = Array.Empty<LibreHardwareSensorReading>();
            return false;
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public void LibreHardwareTelemetryProvider_TransparentlyExposesProbeLastError()
    {
        // 透传：UI『传感器状态』尾注可查（并入 C-1 文案）。
        var probe = new StubProbe { LastError = "InvalidOperationException: open failed" };
        var provider = new LibreHardwareTelemetryProvider(probe);

        Assert.Equal("InvalidOperationException: open failed", provider.LastError);
    }

    [Fact]
    public void LibreHardwareProbe_WhenPawnIoMissing_ReportsPawnIoMissingWithoutOpening()
    {
        var openCalled = false;
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => false,
            isElevated: () => true,
            open: () => openCalled = true,
            readSensors: () => Array.Empty<LibreHardwareSensorReading>());

        Assert.Equal(ProbeDiagnosticState.PawnIoMissing, probe.DiagnosticState);
        Assert.False(openCalled);
        Assert.False(probe.TryRead(out _));
    }

    [Fact]
    public void LibreHardwareProbe_WhenNotElevated_ReportsInsufficientPrivilegesWithoutOpening()
    {
        var openCalled = false;
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => true,
            isElevated: () => false,
            open: () => openCalled = true,
            readSensors: () => Array.Empty<LibreHardwareSensorReading>());

        Assert.Equal(ProbeDiagnosticState.InsufficientPrivileges, probe.DiagnosticState);
        Assert.False(openCalled);
        Assert.False(probe.TryRead(out _));
    }

    [Fact]
    public void LibreHardwareProbe_WhenOpenThrows_ReportsOpenFailedAndRetainsLastError()
    {
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => true,
            isElevated: () => true,
            open: () => throw new InvalidOperationException("driver open failed"),
            readSensors: () => Array.Empty<LibreHardwareSensorReading>());

        Assert.Equal(ProbeDiagnosticState.OpenFailed, probe.DiagnosticState);
        Assert.NotNull(probe.LastError);
        Assert.Contains("driver open failed", probe.LastError);
        Assert.False(probe.TryRead(out _));
    }

    [Fact]
    public void LibreHardwareProbe_WhenOpenSucceedsButNoFiniteTemperature_ReportsNoTemperatureSensors()
    {
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => true,
            isElevated: () => true,
            open: () => { },
            readSensors: () => new[]
            {
                new LibreHardwareSensorReading("CPU Package", LibreHardwareSensorKind.Temperature, double.NaN),
                new LibreHardwareSensorReading("CPU Total", LibreHardwareSensorKind.Load, 15.0),
            });

        Assert.Equal(ProbeDiagnosticState.NoTemperatureSensors, probe.DiagnosticState);
        Assert.True(probe.TryRead(out _));
        Assert.Equal(ProbeDiagnosticState.NoTemperatureSensors, probe.DiagnosticState);
    }

    [Fact]
    public void LibreHardwareProbe_WhenFiniteTemperatureRead_ReportsOk()
    {
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => true,
            isElevated: () => true,
            open: () => { },
            readSensors: () => new[]
            {
                new LibreHardwareSensorReading("CPU Package", LibreHardwareSensorKind.Temperature, 62.5),
            });

        Assert.True(probe.TryRead(out _));
        Assert.Equal(ProbeDiagnosticState.Ok, probe.DiagnosticState);
    }

    [Fact]
    public void LibreHardwareTelemetryProvider_TransparentlyExposesDiagnosticState()
    {
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => false,
            isElevated: () => true,
            open: () => { },
            readSensors: () => Array.Empty<LibreHardwareSensorReading>());
        var provider = new LibreHardwareTelemetryProvider(probe);

        Assert.Equal(ProbeDiagnosticState.PawnIoMissing, provider.DiagnosticState);
    }

    [Fact]
    public void LibreHardwareProbe_WhenOnlyUnmappedTemperatureSensor_ReportsNoTemperatureSensors()
    {
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => true,
            isElevated: () => true,
            open: () => { },
            readSensors: () => new[]
            {
                new LibreHardwareSensorReading("CPU Core #1 Distance to TjMax", LibreHardwareSensorKind.Temperature, 30.0),
                new LibreHardwareSensorReading("CPU Core #1 Average", LibreHardwareSensorKind.Temperature, 55.0),
            });

        Assert.True(probe.TryRead(out _));
        Assert.Equal(ProbeDiagnosticState.NoTemperatureSensors, probe.DiagnosticState);
    }

    [Fact]
    public void LibreHardwareProbe_WhenIsElevatedThrows_ReportsOpenFailedAndRetainsLastError()
    {
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => true,
            isElevated: () => throw new UnauthorizedAccessException("token check failed"),
            open: () => { },
            readSensors: () => Array.Empty<LibreHardwareSensorReading>());

        Assert.Equal(ProbeDiagnosticState.OpenFailed, probe.DiagnosticState);
        Assert.NotNull(probe.LastError);
        Assert.Contains("token check failed", probe.LastError);
    }

    [Fact]
    public void LibreHardwareProbe_WhenTryReadThrows_ReportsOpenFailedAndRetainsLastError()
    {
        using var probe = new LibreHardwareProbe(
            isPawnIoInstalled: () => true,
            isElevated: () => true,
            open: () => { },
            readSensors: () => throw new InvalidOperationException("sensor read boom"));

        Assert.False(probe.TryRead(out _));
        Assert.Equal(ProbeDiagnosticState.OpenFailed, probe.DiagnosticState);
        Assert.NotNull(probe.LastError);
        Assert.Contains("sensor read boom", probe.LastError);
    }
}

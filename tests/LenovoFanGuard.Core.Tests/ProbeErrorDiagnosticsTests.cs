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
}

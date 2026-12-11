using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 探针异常诊断文本（D-1）：异常类型+消息+HRESULT/Win32 错误码（Win32Exception 优先 NativeErrorCode），
/// 供 Trace 留痕与 UI『传感器状态』尾注查证。
/// </summary>
public static class ProbeErrorDiagnostics
{
    public static string Describe(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var builder = new StringBuilder();
        builder.Append(exception.GetType().Name).Append(": ").Append(exception.Message);
        if (exception is Win32Exception win32)
        {
            builder.Append(" (Win32=").Append(win32.NativeErrorCode).Append(')');
        }
        else
        {
            builder.Append(" (HResult=0x").Append(exception.HResult.ToString("X8")).Append(')');
        }

        if (exception.InnerException is { } inner)
        {
            builder.Append(" → ").Append(inner.GetType().Name).Append(": ").Append(inner.Message);
        }

        return builder.ToString();
    }
}

/// <summary>
/// 探针失败留痕（D-1）：记录失败原因并返回 false——『失败即降级』行为契约不变，
/// 不再裸吞异常；真实 Computer.Open 失败路径实机 notCovered（无管理员/无 LHM 环境不可控）。
/// </summary>
public sealed class ProbeFailureRecorder
{
    /// <summary>最近一次失败的诊断文本（成功不清除，供查证）。</summary>
    public string? LastError { get; private set; }

    /// <summary>记录失败原因（Trace 留痕），返回 false 表示失败即降级。</summary>
    public bool Record(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var text = ProbeErrorDiagnostics.Describe(exception);
        LastError = text;
        Trace.WriteLine($"[LenovoFanGuard] LibreHardwareProbe failure: {text}");
        return false;
    }
}

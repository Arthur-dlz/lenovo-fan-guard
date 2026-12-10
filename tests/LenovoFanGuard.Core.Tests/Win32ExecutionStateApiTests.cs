using System.ComponentModel;
using LenovoFanGuard.Core.Power;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Power;

/// <summary>
/// Win32ExecutionStateApi 契约：调用前必须清 OS 线程级 last-error
/// （kernel32!SetLastError(0)；Marshal.SetLastPInvokeError(0) 只清托管缓存，
/// SetLastError=true 的封送器会在调用后用 OS 旧错误码覆盖缓存，导致成功调用被误判失败），
/// previous==0 时按错误码判定成败，previous!=0 一律成功不读错误码。
/// 真实 OS 错误码语义属实机验证（notCovered），此处锁「清错误码先于调用」的顺序与判定逻辑。
/// </summary>
public sealed class Win32ExecutionStateApiTests
{
    [Fact]
    public void SetExecutionState_ClearsOsLastErrorBeforeInvoke()
    {
        var order = new List<string>();
        var api = new Win32ExecutionStateApi(
            invoke: _ =>
            {
                order.Add("invoke");
                return 1u; // previous != 0：成功路径不应读错误码
            },
            clearLastError: () => order.Add("clear"),
            getLastError: () =>
            {
                order.Add("getError");
                return 0;
            });

        api.SetExecutionState(0x80000001);

        Assert.Equal(new[] { "clear", "invoke" }, order);
    }

    [Fact]
    public void SetExecutionState_PreviousZeroAndNoError_DoesNotThrow()
    {
        // Win32 语义：返回 0 且无错误码按「上次状态为 0」处理（允许）。
        var api = new Win32ExecutionStateApi(
            invoke: _ => 0u,
            clearLastError: () => { },
            getLastError: () => 0);

        var exception = Record.Exception(() => api.SetExecutionState(0x80000001));

        Assert.Null(exception);
    }

    [Fact]
    public void SetExecutionState_PreviousZeroAndError_ThrowsWin32Exception()
    {
        var api = new Win32ExecutionStateApi(
            invoke: _ => 0u,
            clearLastError: () => { },
            getLastError: () => 5);

        var exception = Record.Exception(() => api.SetExecutionState(0x80000001));

        var win32 = Assert.IsType<Win32Exception>(exception);
        Assert.Equal(5, win32.NativeErrorCode);
    }

    [Fact]
    public void SetExecutionState_PreviousNonZero_DoesNotThrowAndDoesNotReadError()
    {
        var api = new Win32ExecutionStateApi(
            invoke: _ => 0x80000003u,
            clearLastError: () => { },
            getLastError: () => throw new InvalidOperationException("成功路径不应读错误码"));

        var exception = Record.Exception(() => api.SetExecutionState(0x80000001));

        Assert.Null(exception);
    }
}

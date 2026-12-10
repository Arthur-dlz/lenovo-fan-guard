using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LenovoFanGuard.Core.Power;

/// <summary>
/// 真实 P/Invoke 实现：返回 0 且 last-error 非 0 视为失败并抛
/// <see cref="Win32Exception"/>；返回 0 且无错误码按「上次状态为 0」处理（Win32 语义允许）；
/// 返回非 0 一律成功且不读错误码。
/// </summary>
/// <remarks>
/// 调用前必须清 OS 线程级 last-error（kernel32!SetLastError(0)）：
/// <see cref="Marshal.SetLastPInvokeError(int)"/> 只清托管缓存，SetLastError=true 的封送器
/// 会在 P/Invoke 返回后用 OS 旧错误码覆盖缓存，导致成功调用被误判为失败。
/// 真实 OS 错误码语义属实机验证（notCovered）；internal 注入构造仅供单测锁
/// 「清错误码先于调用」的顺序与判定逻辑。
/// </remarks>
public sealed class Win32ExecutionStateApi : IExecutionStateApi
{
    private readonly Func<uint, uint> _invoke;
    private readonly Action _clearLastError;
    private readonly Func<int> _getLastError;

    public Win32ExecutionStateApi()
        : this(
            SetThreadExecutionState,
            static () => SetLastError(0),
            Marshal.GetLastPInvokeError)
    {
    }

    internal Win32ExecutionStateApi(
        Func<uint, uint> invoke,
        Action clearLastError,
        Func<int> getLastError)
    {
        _invoke = invoke ?? throw new ArgumentNullException(nameof(invoke));
        _clearLastError = clearLastError ?? throw new ArgumentNullException(nameof(clearLastError));
        _getLastError = getLastError ?? throw new ArgumentNullException(nameof(getLastError));
    }

    public void SetExecutionState(uint flags)
    {
        // 先清 OS 线程级 last-error，避免封送器读到上一次调用遗留的错误码。
        _clearLastError();
        var previous = _invoke(flags);
        if (previous == 0)
        {
            var error = _getLastError();
            if (error != 0)
            {
                throw new Win32Exception(
                    error, $"SetThreadExecutionState(0x{flags:X8}) 调用失败。");
            }
        }
    }

    [DllImport("kernel32.dll")]
    private static extern void SetLastError(uint dwErrCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}

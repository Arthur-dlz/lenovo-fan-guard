using System.ComponentModel;
using System.Runtime.InteropServices;

namespace LenovoFanGuard.Core.Power;

/// <summary>
/// 真实 P/Invoke 实现：返回 0 且 last-error 非 0 视为失败并抛
/// <see cref="Win32Exception"/>；返回 0 且无错误码按「上次状态为 0」处理（Win32 语义允许）。
/// </summary>
public sealed class Win32ExecutionStateApi : IExecutionStateApi
{
    public void SetExecutionState(uint flags)
    {
        // 先清 last-error，避免读到上一次调用遗留的错误码。
        Marshal.SetLastPInvokeError(0);
        var previous = SetThreadExecutionState(flags);
        if (previous == 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != 0)
            {
                throw new Win32Exception(
                    error, $"SetThreadExecutionState(0x{flags:X8}) 调用失败。");
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}

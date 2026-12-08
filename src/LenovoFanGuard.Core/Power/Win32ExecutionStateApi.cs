using System.Runtime.InteropServices;

namespace LenovoFanGuard.Core.Power;

/// <summary>真实 P/Invoke 实现；返回值无可靠成功语义，显式丢弃。</summary>
public sealed class Win32ExecutionStateApi : IExecutionStateApi
{
    public void SetExecutionState(uint flags)
    {
        _ = SetThreadExecutionState(flags);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint esFlags);
}

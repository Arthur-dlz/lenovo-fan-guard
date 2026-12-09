namespace LenovoFanGuard.Core.Power;

/// <summary>
/// <c>SetThreadExecutionState</c> 的薄封装（可 Mock）。
/// Win32 返回值为上一次执行状态：0 既可能是失败，也可能是上次状态为 0，
/// 因此实现必须结合 <c>GetLastError</c> 判定失败并在失败时抛
/// <see cref="System.ComponentModel.Win32Exception"/>，不得静默丢弃返回值。
/// </summary>
public interface IExecutionStateApi
{
    void SetExecutionState(uint flags);
}

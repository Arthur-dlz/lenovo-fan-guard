namespace LenovoFanGuard.Core.Power;

/// <summary>
/// <c>SetThreadExecutionState</c> 的薄封装（可 Mock）。
/// Win32 返回值为上一次执行状态，0 既可能是失败也可能是上次状态为 0，
/// 本层不把返回值当作成功/失败判据。
/// </summary>
public interface IExecutionStateApi
{
    void SetExecutionState(uint flags);
}

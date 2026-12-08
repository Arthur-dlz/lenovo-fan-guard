namespace LenovoFanGuard.Core.Power;

/// <summary>
/// 基于 <c>SetThreadExecutionState</c> 的挂机护航实现（阻断 S0 的 Event 506）。
/// 注意：该 API 是线程级状态，<see cref="Enable"/>、<see cref="Disable"/> 与
/// <see cref="Dispose"/> 必须在同一长期存活线程（通常是 UI 线程）调用。
/// </summary>
public sealed class ExecutionStateSleepGuard : ISleepGuard
{
    private readonly IExecutionStateApi _api;
    private bool _active;
    private bool _disposed;

    public ExecutionStateSleepGuard() : this(new Win32ExecutionStateApi())
    {
    }

    public ExecutionStateSleepGuard(IExecutionStateApi api)
    {
        ArgumentNullException.ThrowIfNull(api);
        _api = api;
    }

    /// <inheritdoc />
    public bool IsActive => _active;

    /// <inheritdoc />
    public void Enable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_active)
        {
            return;
        }

        _api.SetExecutionState(ExecutionStateFlags.KeepAwake);
        _active = true;
    }

    /// <inheritdoc />
    public void Disable()
    {
        if (!_active)
        {
            return;
        }

        _api.SetExecutionState(ExecutionStateFlags.Release);
        _active = false;
    }

    /// <summary>
    /// 幂等释放：非活跃时只标记已释放；活跃时先标记已释放并清状态，再做 best-effort
    /// 释放，异常不向 using/调用方抛出（系统执行状态由 OS 在进程退出时兜底清理）。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var wasActive = _active;
        _active = false;

        if (wasActive)
        {
            try
            {
                _api.SetExecutionState(ExecutionStateFlags.Release);
            }
            catch
            {
                // best-effort：释放失败不影响 Dispose 返回，也不改写已清空的活跃状态。
            }
        }
    }
}

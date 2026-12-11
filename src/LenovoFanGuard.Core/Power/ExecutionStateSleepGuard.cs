namespace LenovoFanGuard.Core.Power;

/// <summary>
/// 基于 <c>SetThreadExecutionState</c> 的挂机护航实现（阻断 S0 的 Event 506）。
/// 该 API 是线程级状态：首次 <see cref="Enable"/> 或 <see cref="Disable"/> 的线程被记为
/// owner，之后在其它线程调用会抛 <see cref="InvalidOperationException"/>，避免线程级状态
/// 被跨线程覆盖。<see cref="Dispose"/> 跨线程调用<b>不抛</b>（IDisposable 契约优先），
/// 只跳过线程级覆盖，由 OS 进程退出兜底清理（见 Dispose 注释）。
/// 请始终在同一长期存活线程（通常是 UI 线程）使用 Enable/Disable。
/// </summary>
public sealed class ExecutionStateSleepGuard : ISleepGuard
{
    private readonly IExecutionStateApi _api;
    private readonly object _gate = new();
    private volatile bool _active;
    private bool _disposed;
    private int? _ownerThreadId;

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
        lock (_gate)
        {
            EnsureOwnerThread();
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active)
            {
                return;
            }

            _api.SetExecutionState(ExecutionStateFlags.KeepAwake);
            _active = true;
        }
    }

    /// <inheritdoc />
    public void Disable()
    {
        lock (_gate)
        {
            EnsureOwnerThread();
            if (!_active)
            {
                return;
            }

            _api.SetExecutionState(ExecutionStateFlags.Release);
            _active = false;
        }
    }

    /// <summary>
    /// 幂等释放：非活跃时只标记已释放；活跃时先标记已释放并清状态，再做 best-effort
    /// 释放，异常不向 using/调用方抛出（系统执行状态由 OS 在进程退出时兜底清理）。
    /// 跨线程调用不抛（IDisposable 契约要求 Dispose 不抛异常，避免 using/finally
    /// 掩盖原始异常）：只记日志性跳过，不做线程级覆盖。
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_ownerThreadId is { } owner && owner != Environment.CurrentManagedThreadId)
            {
                // 跨线程 Dispose 不抛：线程级执行状态由 OS 在进程退出时兜底清理。
                return;
            }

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

    /// <summary>
    /// 把首次调用的线程记为 owner；之后跨线程调用直接拒绝。这样线程级执行状态不会被
    /// 其它线程的 Release/KeepAwake 覆盖（例如 Enable 与 Dispose 竞态后在释放之后又把
    /// KeepAwake 写回去，导致机器长时间停在 ES_DISPLAY_REQUIRED）。
    /// </summary>
    private void EnsureOwnerThread()
    {
        var current = Environment.CurrentManagedThreadId;
        if (_ownerThreadId is { } owner && owner != current)
        {
            throw new InvalidOperationException(
                $"ExecutionStateSleepGuard 是线程级封装：首次调用线程（{owner}）之外不得调用" +
                $"（当前线程 {current}）。");
        }

        _ownerThreadId = current;
    }
}

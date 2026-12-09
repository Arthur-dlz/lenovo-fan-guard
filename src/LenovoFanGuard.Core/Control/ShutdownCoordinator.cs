namespace LenovoFanGuard.Core.Control;

/// <summary>
/// 收尾闸门：注销/关机开始后冻结 App 侧全部硬件改档写入与定时刷新，
/// 让随后的 RestoreDefault（NORMAL / 初始 DYTC 档）不被 tick 或菜单改档覆盖。
/// 关键约束：
/// - 会话结束标志（<see cref="BeginSessionEnding"/>）只冻结写入，<b>不</b>置关闭标志，
///   避免 Shutdown() 因“已关闭”而早退跳过清理；关闭标志由 <see cref="TryBeginShutdown"/> 独占。
/// - 写入动作在锁内执行；<see cref="BeginSessionEnding"/> 与 <see cref="TryBeginShutdown"/>
///   都会等待在飞写入结束后才返回，且返回后新写入立即被拒。
/// - <see cref="TryBeginShutdown"/> 的锁在返回前释放，不与随后遥测线程 Wait 互等。
/// </summary>
public sealed class ShutdownCoordinator
{
    private readonly object _gate = new();
    private int _sessionEnding;
    private int _shuttingDown;

    /// <summary>会话结束（注销/关机）已开始。</summary>
    public bool IsSessionEnding => Volatile.Read(ref _sessionEnding) != 0;

    /// <summary>Shutdown 清理已开始（或已完成）。</summary>
    public bool IsShuttingDown => Volatile.Read(ref _shuttingDown) != 0;

    /// <summary>任一收尾路径已开始：tick 与改档写入都应跳过。</summary>
    public bool IsStopping => IsSessionEnding || IsShuttingDown;

    /// <summary>定时轮询是否应跳过。</summary>
    public bool ShouldSkipTimerTick => IsStopping;

    /// <summary>
    /// 标记会话结束（幂等）：只冻结写入，不消耗 Shutdown 清理。
    /// 返回时在飞写入已结束，后续写入被拒。
    /// </summary>
    public void BeginSessionEnding()
    {
        lock (_gate)
        {
            Volatile.Write(ref _sessionEnding, 1);
        }
    }

    /// <summary>
    /// 尝试开始 Shutdown 清理：首次返回 true，之后返回 false（幂等）。
    /// 返回 true 时在飞写入已结束，且后续写入被拒。
    /// </summary>
    public bool TryBeginShutdown()
    {
        if (Interlocked.Exchange(ref _shuttingDown, 1) != 0)
        {
            return false;
        }

        // 短暂持锁 drain 在飞写入；锁在返回前释放，不覆盖后续遥测 Wait。
        lock (_gate)
        {
        }

        return true;
    }

    /// <summary>收尾前执行定时刷新；收尾已开始则跳过并返回 false。</summary>
    public bool TryRunTimerTick(Action tick) => TryRunHardwareWrite(tick);

    /// <summary>
    /// 收尾前执行一次硬件改档写入；收尾已开始则跳过并返回 false。
    /// 与收尾标志的置位互斥，保证返回后不会再有写入越过闸门。
    /// </summary>
    public bool TryRunHardwareWrite(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        lock (_gate)
        {
            if (IsStopping)
            {
                return false;
            }

            action();
            return true;
        }
    }
}

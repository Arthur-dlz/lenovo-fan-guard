namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 用两次 <c>GetSystemTimes</c> 读数差计算全机器平均 CPU 占用率。
/// 首次读只建立基线（返回 false）；源失败返回 false 且不改基线；
/// 计数回退（重启/计数器重置）当次返回 false，并把当前读数存为新基线。
/// </summary>
public sealed class SystemTimesCpuUsageSampler
{
    private readonly ISystemTimesSource _source;
    private readonly object _gate = new();
    private SystemTimesSample? _previous;

    public SystemTimesCpuUsageSampler(ISystemTimesSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        _source = source;
    }

    public bool TryGetUsagePercent(out double usagePercent)
    {
        usagePercent = 0;

        lock (_gate)
        {
            if (!_source.TryRead(out var current))
            {
                return false;
            }

            if (_previous is not { } previous)
            {
                _previous = current;
                return false;
            }

            // 三项任一变小即判定计数回退，重建基线，本次不给读数。
            if (current.Idle < previous.Idle ||
                current.Kernel < previous.Kernel ||
                current.User < previous.User)
            {
                _previous = current;
                return false;
            }

            var deltaIdle = current.Idle - previous.Idle;
            var deltaKernel = current.Kernel - previous.Kernel;
            var deltaUser = current.User - previous.User;
            var total = deltaKernel + deltaUser;

            _previous = current;

            if (total == 0 || deltaIdle > total)
            {
                return false;
            }

            usagePercent = (total - deltaIdle) * 100.0 / total;
            return true;
        }
    }
}

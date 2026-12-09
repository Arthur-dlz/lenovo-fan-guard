namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// <see cref="IEnergyDrvTransport"/> 的真实实现：按 <c>docs/HARDWARE-PROTOCOL.md</c>
/// 的实测协议映射到 DeviceIoControl 调用。
/// </summary>
public sealed class EnergyDrvTransport : IEnergyDrvTransport
{
    private readonly IEnergyDrvIo _io;
    private readonly TimeProvider _time;
    private readonly Action<TimeSpan> _sleep;

    public EnergyDrvTransport() : this(new Win32EnergyDrvIo())
    {
    }

    public EnergyDrvTransport(IEnergyDrvIo io)
        : this(io, TimeProvider.System, static delay => Thread.Sleep(delay))
    {
    }

    /// <summary>
    /// 可注入时钟与睡眠的构造：<paramref name="timeProvider"/> 用于超时判定，
    /// <paramref name="sleep"/> 用于轮询间隔（测试注入即可脱真实等待）。
    /// </summary>
    public EnergyDrvTransport(IEnergyDrvIo io, TimeProvider timeProvider, Action<TimeSpan> sleep)
    {
        ArgumentNullException.ThrowIfNull(io);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(sleep);
        _io = io;
        _time = timeProvider;
        _sleep = sleep;
    }

    public uint ReadMaxCoolingState()
        => _io.Invoke(
            EnergyDrvProtocol.MaxCoolingReadIoctl,
            new[] { EnergyDrvProtocol.MaxCoolingReadParameter },
            sizeof(uint));

    /// <summary>读 0x831020C4 并解码为 <see cref="MaxCoolingState"/>（单次读，不容忍翻转延迟）。</summary>
    public MaxCoolingState ReadMaxCoolingStateDecoded()
        => EnergyDrvProtocol.DecodeMaxCoolingState(ReadMaxCoolingState());

    /// <summary>
    /// 阻塞式诊断/CLI 辅助：写强冷后轮询 0x831020C4，直到解码为期望状态
    /// （<paramref name="enabled"/> 为 true 期望 Fast，false 期望 Normal）或超时，
    /// 返回最后一次解码结果。默认 200ms 超时、50ms 轮询（实测 EC 翻转约 100–200ms）。
    /// 参数约束：<paramref name="timeout"/> 不得为负，<paramref name="pollInterval"/> 必须大于零
    /// （校验先于任何 IOCTL 读）；实际睡眠按剩余时间钳制，阻塞时长不超过 timeout。
    /// 超时判定用 <see cref="TimeProvider.GetTimestamp"/> 单调钟，不受系统墙钟回拨影响。
    /// 控制器控制路径不调用本方法，禁止在 UI 线程调用；翻转更慢的机型可传更长 timeout。
    /// </summary>
    public MaxCoolingState WaitForMaxCoolingState(
        bool enabled,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null)
    {
        if (timeout is { } explicitTimeout && explicitTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "超时不得为负值。");
        }

        if (pollInterval is { } explicitInterval && explicitInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollInterval), pollInterval, "轮询间隔必须大于零。");
        }

        var waitFor = enabled ? MaxCoolingState.Fast : MaxCoolingState.Normal;
        var limit = timeout ?? TimeSpan.FromMilliseconds(200);
        var interval = pollInterval ?? TimeSpan.FromMilliseconds(50);
        var start = _time.GetTimestamp();

        var state = ReadMaxCoolingStateDecoded();
        while (state != waitFor)
        {
            var remaining = limit - _time.GetElapsedTime(start);
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            _sleep(interval < remaining ? interval : remaining);
            state = ReadMaxCoolingStateDecoded();
        }

        return state;
    }

    public bool WriteMaxCooling(bool enabled)
    {
        try
        {
            _io.Invoke(
                EnergyDrvProtocol.MaxCoolingWriteIoctl,
                EnergyDrvProtocol.MaxCoolingPayload(enabled),
                0);
            return true;
        }
        catch
        {
            // 写路径失败必须走返回值，不得抛给调用方（退出兜底依赖它继续往下走）。
            return false;
        }
    }

    public uint QueryDytc()
        => _io.Invoke(
            EnergyDrvProtocol.DytcIoctl,
            new[] { EnergyDrvProtocol.DytcQuery },
            sizeof(uint));

    public bool TryGetDytcPerformance(out uint mode)
    {
        mode = 0;
        try
        {
            return _io.TryInvoke(
                EnergyDrvProtocol.DytcIoctl,
                new[] { EnergyDrvProtocol.DytcGet },
                out mode);
        }
        catch
        {
            // 兜底：GET 失败不得抛，调用方依赖 false 跳过 DYTC 回写。
            mode = 0;
            return false;
        }
    }

    public bool SetDytcPerformance(uint mode)
    {
        try
        {
            _io.Invoke(EnergyDrvProtocol.DytcIoctl, new[] { mode }, sizeof(uint));
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool RestoreDytcPerformance(uint? initialMode)
    {
        if (initialMode is not { } mode)
        {
            // 没有初始档：只停续保，不写任何 DYTC 值。
            return true;
        }

        try
        {
            _io.Invoke(EnergyDrvProtocol.DytcIoctl, new[] { mode }, sizeof(uint));
            return true;
        }
        catch
        {
            return false;
        }
    }
}

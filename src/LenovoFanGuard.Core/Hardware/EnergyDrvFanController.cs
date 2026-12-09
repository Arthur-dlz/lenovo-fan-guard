namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// 风扇控制器实现：三级档位切换 + 8.95s 强冷续保 + 30s DYTC 续保 + 退出兜底。
/// 另带独立 3h（2–4h 可配）强冷安全超时，防止 24×7 死锁 100% 强冷
/// （见 <c>docs/HARDWARE-PROTOCOL.md</c> 与 <c>docs/实机实测补充约束-2026-12-06.md</c>）。
/// 本类不做温度迟滞决策（归 ThermalPolicyEngine）；EC 翻转 100–200ms 由 CLI 观测。
/// </summary>
public sealed class EnergyDrvFanController : IFanController
{
    private static readonly TimeSpan MaxCoolingRefreshInterval = TimeSpan.FromSeconds(8.95);
    private static readonly TimeSpan DytcRefreshInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MinimumSafetyTimeout = TimeSpan.FromHours(2);
    private static readonly TimeSpan MaximumSafetyTimeout = TimeSpan.FromHours(4);
    private static readonly TimeSpan DefaultSafetyTimeout = TimeSpan.FromHours(3);

    private readonly IEnergyDrvTransport _transport;
    private readonly TimeProvider _time;
    private readonly bool _hasInitialDytc;
    private readonly uint _initialDytcMode;
    private DateTimeOffset _lastMaxRefresh;
    private DateTimeOffset _lastDytcRefresh;
    private DateTimeOffset _maxCoolingDeadline;

    public EnergyDrvFanController() : this(new EnergyDrvTransport())
    {
    }

    public EnergyDrvFanController(
        IEnergyDrvTransport transport,
        TimeProvider? timeProvider = null,
        TimeSpan? maxCoolingSafetyTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
        _time = timeProvider ?? TimeProvider.System;
        MaxCoolingSafetyTimeout = maxCoolingSafetyTimeout ?? DefaultSafetyTimeout;
        if (MaxCoolingSafetyTimeout < MinimumSafetyTimeout || MaxCoolingSafetyTimeout > MaximumSafetyTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxCoolingSafetyTimeout), MaxCoolingSafetyTimeout, "强冷安全超时必须落在 2–4 小时。");
        }

        _hasInitialDytc = _transport.TryGetDytcPerformance(out _initialDytcMode);
    }

    /// <inheritdoc />
    public FanLevel CurrentLevel { get; private set; } = FanLevel.EcAuto;

    /// <summary>强冷是否因安全超时被强制回落（最近一次 Tick/RestoreDefault 后有效）。</summary>
    public bool MaxCoolingTimedOut { get; private set; }

    /// <summary>强冷安全超时（默认 3h，允许 2–4h）。</summary>
    public TimeSpan MaxCoolingSafetyTimeout { get; }

    /// <summary>
    /// 强冷剩余安全时限：非强冷返回 null；强冷时返回距 deadline 的时长，已到期返回
    /// <see cref="TimeSpan.Zero"/>。只读属性，不调用 Tick、不写设备，供仪表盘显示倒计时。
    /// </summary>
    public TimeSpan? RemainingMaxCoolingTime
    {
        get
        {
            if (CurrentLevel != FanLevel.MaxCooling)
            {
                return null;
            }

            var remaining = _maxCoolingDeadline - _time.GetUtcNow();
            return remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
    }

    /// <inheritdoc />
    public void SetLevel(FanLevel level)
    {
        switch (level)
        {
            case FanLevel.MaxCooling:
                _transport.WriteMaxCooling(true);
                CurrentLevel = FanLevel.MaxCooling;
                _lastMaxRefresh = _time.GetUtcNow();
                _maxCoolingDeadline = _lastMaxRefresh + MaxCoolingSafetyTimeout;
                MaxCoolingTimedOut = false;
                break;

            case FanLevel.DytcPerformance:
                _transport.WriteMaxCooling(false);
                _transport.SetDytcPerformance(EnergyDrvProtocol.DytcPerformanceMode);
                CurrentLevel = FanLevel.DytcPerformance;
                _lastDytcRefresh = _time.GetUtcNow();
                MaxCoolingTimedOut = false;
                break;

            case FanLevel.EcAuto:
                _transport.WriteMaxCooling(false);
                CurrentLevel = FanLevel.EcAuto;
                MaxCoolingTimedOut = false;
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(level), level, "未知风扇档位。");
        }
    }

    /// <summary>
    /// 由调用方按固定间隔（CLI 用 500ms）驱动：强冷满 8.95s 刷新一次 NORMAL→FAST
    /// （不补做错过多个周期）、DYTC 满 30s 重发 SET、到达 3h 安全超时强制兜底回落。
    /// </summary>
    public void Tick()
    {
        var now = _time.GetUtcNow();

        if (CurrentLevel == FanLevel.MaxCooling)
        {
            if (now >= _maxCoolingDeadline)
            {
                RestoreDefaultCore();
                MaxCoolingTimedOut = true;
                return;
            }

            if (now < _lastMaxRefresh)
            {
                // 时钟回退：重置基准，不刷新。
                _lastMaxRefresh = now;
                return;
            }

            if (now - _lastMaxRefresh >= MaxCoolingRefreshInterval)
            {
                _transport.WriteMaxCooling(false);
                _transport.WriteMaxCooling(true);
                _lastMaxRefresh = now;
            }

            return;
        }

        if (CurrentLevel == FanLevel.DytcPerformance)
        {
            if (now < _lastDytcRefresh)
            {
                _lastDytcRefresh = now;
                return;
            }

            if (now - _lastDytcRefresh >= DytcRefreshInterval)
            {
                _transport.SetDytcPerformance(EnergyDrvProtocol.DytcPerformanceMode);
                _lastDytcRefresh = now;
            }
        }
    }

    /// <inheritdoc />
    public void RestoreDefault()
    {
        try
        {
            RestoreDefaultCore();
        }
        catch
        {
            // 兜底路径不得抛：设备缺失/拔出时会失败，由调用方的直连 NORMAL 写或进程退出兜底。
        }

        MaxCoolingTimedOut = false;
    }

    private void RestoreDefaultCore()
    {
        _transport.WriteMaxCooling(false);
        if (_hasInitialDytc)
        {
            // 只有启动时 GET 成功读到初始档才写回；否则只停续保、不写任何 DYTC 值。
            _transport.RestoreDytcPerformance(_initialDytcMode);
        }

        CurrentLevel = FanLevel.EcAuto;
    }
}

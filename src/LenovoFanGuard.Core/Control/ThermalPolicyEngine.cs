using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Telemetry;

namespace LenovoFanGuard.Core.Control;

/// <summary>
/// 三级分级温控状态机（纯逻辑，无 UI/硬件依赖，可脱硬件单测）：
/// <list type="bullet">
/// <item>Auto：常驻 DYTC 性能档，温度迟滞委托 <see cref="AutoThermalPolicy"/>
/// （≥75°C 持续 3s 切强冷，≤60°C 持续 5s 回落 DYTC 档，不是 NORMAL）。</item>
/// <item>ForceMax：手动锁死强冷，带 <see cref="ThermalPolicyConfig.ForceMaxTimeout"/>
/// 安全超时（默认 3h，2–4h 可配）；超时自动回落 Auto。</item>
/// <item>Normal：归还联想 EC 自主控制。</item>
/// </list>
/// 超时后本实例的 ForceMax 窗口永久关闭：再次 <see cref="SetMode"/> 请求强冷直接拒绝，
/// 杜绝「周期性重申 ForceMax」绕过安全超时构成 24×7 死锁。窗口 deadline 自首次进入起
/// 固定：退出 ForceMax（切 Auto/Normal）后再进入沿用原 deadline、不重开新窗口，窗口
/// 耗尽后同样拒绝——总强冷时长始终受一次 <see cref="ThermalPolicyConfig.ForceMaxTimeout"/>
/// 约束。自动高温兜底不受影响。
/// 首次开窗时读取并校验当时的 <see cref="ThermalPolicyConfig.ForceMaxTimeout"/> 必须落在
/// 2–4h（与 <see cref="ThermalPolicyConfigSanitizer"/> 公开常量同源）；越界抛
/// <see cref="ArgumentOutOfRangeException"/> 且不置窗口标志，修正配置后同一实例可重试。
/// </summary>
public sealed class ThermalPolicyEngine
{
    private readonly ThermalPolicyConfig _config;
    private readonly AutoThermalPolicy _policy;
    private readonly TimeProvider _time;
    private DateTimeOffset _forceMaxDeadline;
    private bool _forceMaxWindowStarted;

    public ThermalPolicyEngine(ThermalPolicyConfig config, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
        _time = timeProvider ?? TimeProvider.System;
        _policy = new AutoThermalPolicy(config);

        // 与托盘启动策略一致：持久化的 ForceMax 不跨重启续期，一律按 Auto 起步。
        Mode = config.Mode == ThermalMode.ForceMax ? ThermalMode.Auto : config.Mode;
        CurrentLevel = Mode switch
        {
            ThermalMode.Auto => FanLevel.DytcPerformance,
            ThermalMode.Normal => FanLevel.EcAuto,
            _ => throw new ArgumentOutOfRangeException(nameof(config), config.Mode, "未知温控模式。"),
        };
    }

    /// <summary>当前工作模式。</summary>
    public ThermalMode Mode { get; private set; }

    /// <summary>当前应下发到风扇控制器的档位（以状态机最近一次决策为准）。</summary>
    public FanLevel CurrentLevel { get; private set; }

    /// <summary>最近一次评估是否因安全超时回落（任意一次显式 <see cref="SetMode"/> 清零）。</summary>
    public bool ForceMaxTimedOut { get; private set; }

    /// <summary>ForceMax 窗口是否已因安全超时永久关闭（关闭后不得重开）。</summary>
    public bool ForceMaxWindowClosed { get; private set; }

    /// <summary>
    /// 强冷剩余安全时限：非 ForceMax 返回 null；ForceMax 时返回距 deadline 的时长，
    /// 已到期返回 <see cref="TimeSpan.Zero"/>。
    /// </summary>
    public TimeSpan? RemainingForceMaxTime
    {
        get
        {
            if (Mode != ThermalMode.ForceMax)
            {
                return null;
            }

            var remaining = _forceMaxDeadline - _time.GetUtcNow();
            return remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
    }

    /// <summary>
    /// 显式切换模式。ForceMax 的 deadline 自首次进入起固定：退出再进沿用原 deadline
    /// （不重开新窗口），窗口已耗尽或已因超时关闭时抛
    /// <see cref="InvalidOperationException"/>；已处于 ForceMax 时重申不重置 deadline。
    /// 首次开窗时读取并校验当时的 <see cref="ThermalPolicyConfig.ForceMaxTimeout"/>
    /// 必须落在 2–4h，越界抛 <see cref="ArgumentOutOfRangeException"/> 且不置窗口标志
    /// （修正配置后同一实例可重试）；窗口一旦开始，运行中改配置不影响当前 deadline。
    /// Auto 常驻 DYTC 性能档，Normal 归还 EC。
    /// </summary>
    public void SetMode(ThermalMode mode)
    {
        switch (mode)
        {
            case ThermalMode.ForceMax:
                if (ForceMaxWindowClosed)
                {
                    throw new InvalidOperationException(
                        "强冷窗口已因安全超时关闭，本实例不再接受 ForceMax。");
                }

                if (Mode == ThermalMode.ForceMax)
                {
                    // 重申不延长窗口：沿用原 deadline，避免周期刷新续命。
                    return;
                }

                if (!_forceMaxWindowStarted)
                {
                    // 首次进入：从现在起算完整窗口。校验读的是开窗当时的 config 值；
                    // 越界抛异常且不置窗口标志，修正配置后同一实例可重试。
                    var timeout = _config.ForceMaxTimeout;
                    if (timeout < ThermalPolicyConfigSanitizer.MinForceMaxTimeout
                        || timeout > ThermalPolicyConfigSanitizer.MaxForceMaxTimeout)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(ThermalPolicyConfig.ForceMaxTimeout),
                            timeout,
                            "强冷安全超时必须落在 2–4 小时。");
                    }

                    _forceMaxDeadline = _time.GetUtcNow() + timeout;
                    _forceMaxWindowStarted = true;
                }
                else if (_time.GetUtcNow() >= _forceMaxDeadline)
                {
                    // 退出再进也不得绕过安全超时：原窗口已耗尽即永久关闭。
                    ForceMaxWindowClosed = true;
                    throw new InvalidOperationException(
                        "强冷窗口已耗尽，本实例不再接受 ForceMax。");
                }

                Mode = ThermalMode.ForceMax;
                CurrentLevel = FanLevel.MaxCooling;
                ForceMaxTimedOut = false;
                _policy.Reset();
                return;

            case ThermalMode.Auto:
                Mode = ThermalMode.Auto;
                CurrentLevel = FanLevel.DytcPerformance;
                ForceMaxTimedOut = false;
                _policy.Reset();
                return;

            case ThermalMode.Normal:
                Mode = ThermalMode.Normal;
                CurrentLevel = FanLevel.EcAuto;
                ForceMaxTimedOut = false;
                _policy.Reset();
                return;

            default:
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "未知温控模式。");
        }
    }

    /// <summary>
    /// 用一次遥测快照与距上次评估的秒数推进状态机，返回需要切换的档位；不需要切换返回 null。
    /// ForceMax 只检查安全超时（到期回落 Auto 并返回 DYTC 档）；Auto 委托
    /// <see cref="AutoThermalPolicy"/> 做迟滞决策；Normal 与无快照一律返回 null。
    /// </summary>
    public FanLevel? Advance(TelemetrySnapshot? snapshot, double elapsedSeconds)
    {
        if (Mode == ThermalMode.ForceMax)
        {
            if (_time.GetUtcNow() < _forceMaxDeadline)
            {
                return null;
            }

            ForceMaxTimedOut = true;
            ForceMaxWindowClosed = true;
            Mode = ThermalMode.Auto;
            CurrentLevel = FanLevel.DytcPerformance;
            _policy.Reset();
            return FanLevel.DytcPerformance;
        }

        if (Mode != ThermalMode.Auto || snapshot is null)
        {
            return null;
        }

        var level = _policy.Evaluate(snapshot, CurrentLevel, elapsedSeconds);
        if (level is { } next)
        {
            CurrentLevel = next;
        }

        return level;
    }
}

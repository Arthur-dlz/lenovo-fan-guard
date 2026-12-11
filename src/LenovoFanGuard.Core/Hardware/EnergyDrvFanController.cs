using System.ComponentModel;
using LenovoFanGuard.Core.Control;

namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// 风扇控制器实现：三级档位切换 + 8.95s 强冷续保 + 30s DYTC 续保 + 退出兜底。
/// 另带独立 3h（2–4h 可配）强冷安全超时，防止 24×7 死锁 100% 强冷
/// （见 <c>docs/HARDWARE-PROTOCOL.md</c> 与 <c>docs/实机实测补充约束-2026-12-06.md</c>）。
/// 本类不做温度迟滞决策（归 ThermalPolicyEngine）；EC 翻转 100–200ms 由 CLI 观测。
/// 线程安全：状态机写路径由 <c>_sync</c> 串行化（续保 NORMAL→FAST 双写不得被打断）；只读属性
/// 是锁外原子快照（enum/bool/引用原子，deadline 以 long ticks+Volatile 防撕裂，t14 第三轮
/// 必修-3）——挂死 IO 长持锁时 UI 线程读取不得随锁卡死。看门狗/急停/关机拿锁限时
/// （<see cref="WatchdogLockAcquireTimeout"/>），超时走无锁紧急回落（24×7 红线）。
/// </summary>
public sealed class EnergyDrvFanController : IFanController
{
    private static readonly TimeSpan MaxCoolingRefreshInterval = TimeSpan.FromSeconds(8.95);
    private static readonly TimeSpan DytcRefreshInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// 看门狗拿锁限时（评审必修-3）：健康写入为毫秒级，限时内拿不到锁即判定设备 IO 挂死，
    /// 走无锁紧急回落——看门狗不得被跨阻塞 IO 的长持锁饿死（24×7 红线）。
    /// </summary>
    private static readonly TimeSpan WatchdogLockAcquireTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>状态机串行化闸门：状态写路径在锁内执行；只读属性走锁外原子快照。</summary>
    private readonly object _sync = new();

    private readonly IEnergyDrvTransport _transport;
    private readonly TimeProvider _time;
    private readonly uint? _initialDytcMode;
    private DateTimeOffset _lastMaxRefresh;
    private DateTimeOffset _lastDytcRefresh;

    /// <summary>
    /// 强冷安全到期时刻（UTC ticks）。t14 第三轮必修-3：DateTimeOffset 16 字节非原子，
    /// 锁外快照读（RemainingMaxCoolingTime）会撕裂——存 long ticks + Volatile 读写。
    /// </summary>
    private long _maxCoolingDeadlineTicks;

    private DateTimeOffset MaxCoolingDeadline
    {
        get => new(Volatile.Read(ref _maxCoolingDeadlineTicks), TimeSpan.Zero);
        set => Volatile.Write(ref _maxCoolingDeadlineTicks, value.UtcDateTime.Ticks);
    }

    /// <summary>
    /// 独立安全看门狗（集成扫描 #66）：挂到强冷安全时限，到点兜底回落，
    /// 不依赖调用方 Tick——Tick 线程挂死不得永久 100% 强冷（24×7 红线）。
    /// 只做到期/退避回落，不做 8.95s/30s 续保（续保语义仍归 Tick）。
    /// </summary>
    private readonly ITimer? _safetyWatchdog;

    /// <summary>已 Dispose：看门狗回调自查退出，防止释放后残留触发写设备（集成评审修-1）。</summary>
    private volatile bool _disposed;

    /// <summary>
    /// 无锁紧急回落代数（t14 第二轮必修-3）：<see cref="EmergencyFallbackWithoutLock"/> 每次执行递增；
    /// SetLevel(MaxCooling) 在 FAST 写前后比对，期间发生过紧急回落即判定挂死写落地会
    /// 覆盖回落结果，改走到期兜底同构路径，不得重新授予完整 3h 强冷。
    /// </summary>
    private int _emergencyGeneration;

    /// <summary>
    /// 强冷续保闩锁：回落未成功（安全时限到期或外部 RestoreDefault 写失败）时置位，
    /// 锁住续保（24×7 红线）。仅 <see cref="SetLevel(FanLevel)"/> 成功路径清除
    /// （用户重新授权强冷）——不得复用 <see cref="MaxCoolingTimedOut"/>：它会被
    /// public RestoreDefault 无条件清掉（App 超时错误路径会调），守卫正确性不得依赖
    /// 「没有别人调 RestoreDefault」。
    /// </summary>
    private bool _maxCoolingRefreshLock;

    /// <summary>
    /// 回落失败后的退避重试时刻：与 <see cref="_maxCoolingDeadlineTicks"/>（安全时限）分离，
    /// 退避不得推进 deadline——否则 RemainingMaxCoolingTime 违背「已到期返回 Zero」契约。
    /// 同 deadline：long ticks + Volatile（无锁紧急回落路径会无锁写本字段，防撕裂）。
    /// </summary>
    private long _maxCoolingRetryAfterTicks;

    private DateTimeOffset MaxCoolingRetryAfter
    {
        get => new(Volatile.Read(ref _maxCoolingRetryAfterTicks), TimeSpan.Zero);
        set => Volatile.Write(ref _maxCoolingRetryAfterTicks, value.UtcDateTime.Ticks);
    }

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
        // 2h/3h/4h 边界与默认值以 ThermalPolicyConfigSanitizer 公开常量为唯一来源（集成评审修-3）。
        MaxCoolingSafetyTimeout = maxCoolingSafetyTimeout ?? ThermalPolicyConfigSanitizer.DefaultForceMaxTimeout;
        if (MaxCoolingSafetyTimeout < ThermalPolicyConfigSanitizer.MinForceMaxTimeout
            || MaxCoolingSafetyTimeout > ThermalPolicyConfigSanitizer.MaxForceMaxTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxCoolingSafetyTimeout), MaxCoolingSafetyTimeout, "强冷安全超时必须落在 2–4 小时。");
        }

        _initialDytcMode = _transport.TryGetDytcPerformance(out var initialMode) ? initialMode : null;

        // 先挂无限期（未入强冷不唤醒）；SetLevel(MaxCooling) 时挂到安全时限。
        _safetyWatchdog = _time.CreateTimer(
            static state => ((EnergyDrvFanController)state!).SafetyWatchdogTick(),
            this,
            Timeout.InfiniteTimeSpan,
            Timeout.InfiniteTimeSpan);
    }

    /// <inheritdoc />
    public FanLevel CurrentLevel
    {
        // t14 第三轮必修-3：只读属性锁外原子快照（enum 原子）——挂死 IO 长持 _sync 时
        // UI 线程读取不得随锁卡死（B-1 仪表盘显示面）。
        get => _currentLevel;
    }

    private volatile FanLevel _currentLevel = FanLevel.EcAuto;

    /// <summary>
    /// 最近一次写设备失败的说明；成功后不清空（由 UI 按内容自行去重）。
    /// 命令路径仍抛 <see cref="System.ComponentModel.Win32Exception"/> 供调用方提示；
    /// 退出兜底路径不抛，靠本属性暴露，避免失败被静默吞掉。
    /// </summary>
    public string? LastWriteFailure
    {
        get => _lastWriteFailure; // 引用原子读。
    }

    private volatile string? _lastWriteFailure;

    /// <summary>强冷是否因安全超时被强制回落（最近一次 Tick/RestoreDefault 后有效）。</summary>
    public bool MaxCoolingTimedOut
    {
        get => _maxCoolingTimedOut; // bool 原子读。
    }

    private volatile bool _maxCoolingTimedOut;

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
            // t14 第三轮必修-3：锁外原子快照（deadline 以 long ticks+Volatile 防撕裂）。
            // 契约不变：非强冷→null、已到期→Zero。
            if (_currentLevel != FanLevel.MaxCooling)
            {
                return null;
            }

            var remaining = MaxCoolingDeadline - _time.GetUtcNow();
            return remaining <= TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
    }

    /// <inheritdoc />
    public void SetLevel(FanLevel level)
    {
        lock (_sync)
        {
            // 评审必修（t14 必修-1）：已 Dispose 实例整类惰性——此前不查 _disposed 会写 FAST
            // 且 ArmSafetyWatchdog 对已释放定时器抛 ObjectDisposedException（风扇停 100% 无
            // 安全超时）。不回归：非 Dispose 实例行为不变（含非法档位仍抛 ArgumentOutOfRangeException）。
            if (_disposed)
            {
                return;
            }

            switch (level)
            {
                case FanLevel.MaxCooling:
                    // t14 第二轮必修-3：FAST 写若挂死后落地，不得无条件覆盖无锁紧急回落的
                    // NORMAL/闩锁/重挂并重新授予完整 3h（拆「Tick 线程挂死不得永久 100% 强冷」
                    // 红线）。写前后比对紧急回落代数，期间发生回落即走到期兜底同构路径。
                    var generationBeforeFastWrite = Volatile.Read(ref _emergencyGeneration);
                    EnsureWrite(_transport.WriteMaxCooling(true), "写强冷 FAST");
                    if (Volatile.Read(ref _emergencyGeneration) != generationBeforeFastWrite)
                    {
                        // 挂死写落地把设备拉回了 FAST：立即写 NORMAL 兜底（RestoreDefaultCore 不抛），
                        // 超时置位如实暴露，不清闩锁、不重挂 3h 挂钟。
                        RestoreDefaultCore();
                        _maxCoolingTimedOut = true;
                        break;
                    }

                    _currentLevel = FanLevel.MaxCooling;
                    _lastMaxRefresh = _time.GetUtcNow();
                    MaxCoolingDeadline = _lastMaxRefresh + MaxCoolingSafetyTimeout;
                    _maxCoolingTimedOut = false;
                    _maxCoolingRefreshLock = false;
                    ArmSafetyWatchdog();
                    break;

                case FanLevel.DytcPerformance:
                    EnsureWrite(_transport.WriteMaxCooling(false), "写强冷 NORMAL");
                    EnsureWrite(
                        _transport.SetDytcPerformance(EnergyDrvProtocol.DytcPerformanceSetRequest),
                        "写 DYTC 性能档");
                    _currentLevel = FanLevel.DytcPerformance;
                    _lastDytcRefresh = _time.GetUtcNow();
                    _maxCoolingTimedOut = false;
                    DisarmSafetyWatchdog();
                    break;

                case FanLevel.EcAuto:
                    EnsureWrite(_transport.WriteMaxCooling(false), "写强冷 NORMAL");
                    _currentLevel = FanLevel.EcAuto;
                    _maxCoolingTimedOut = false;
                    DisarmSafetyWatchdog();
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(level), level, "未知风扇档位。");
            }
        }
    }

    /// <summary>
    /// 由调用方按固定间隔（CLI 用 500ms）驱动：强冷满 8.95s 刷新一次 NORMAL→FAST
    /// （不补做错过多个周期）、DYTC 满 30s 重发 SET、到达 3h 安全超时强制兜底回落。
    /// </summary>
    public void Tick()
    {
        lock (_sync)
        {
            // 评审必修（t14 必修-1）：已 Dispose 实例不得再写设备（续保/DYTC 重发同禁）。
            if (_disposed)
            {
                return;
            }

            TickCore();
        }
    }

    private void TickCore()
    {
        var now = _time.GetUtcNow();

        if (_currentLevel == FanLevel.MaxCooling)
        {
            if (_maxCoolingRefreshLock)
            {
                // 回落失败锁定期（安全超时路径与外部 RestoreDefault 失败路径都会置锁）：
                // 退避到期重试回落（best-effort 自愈），否则整拍零写；绝不走续保分支重拉
                // FAST（24×7 红线），也避免写失败期每拍 EnsureWrite 抛异常刷气球。
                // 闩锁仅 SetLevel 清除——外部调 RestoreDefault 不得解锁续保。
                if (now >= MaxCoolingRetryAfter)
                {
                    RestoreDefaultCore();
                }

                // 超时状态如实暴露（锁不吞超时语义）：RestoreDefault 会清标志，到期就重新置位。
                // 置位条件不得要求仍在强冷——闩锁自愈成功本拍即落 EcAuto，那样会把超时事件
                // 吞掉（App 先 Tick 后读标志 → UI 停留 ForceMax、硬件已 EcAuto、无提示）。
                if (now >= MaxCoolingDeadline)
                {
                    _maxCoolingTimedOut = true;
                }

                return;
            }

            if (now >= MaxCoolingDeadline)
            {
                // 到期兜底不得抛：生产传输失败返回 false（EnergyDrvTransport 全 catch 返 bool，
                // 设备拔出正是 false-return 路径），也可能抛（自定义传输）；统一调不抛的
                // RestoreDefaultCore()。安全超时标志置位必须在其后——RestoreDefaultCore 内部会清该标志。
                // 回落失败时由 RestoreDefaultCore 置续保闩锁并退避重试（见其尾部）。
                RestoreDefaultCore();
                _maxCoolingTimedOut = true;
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
                // t14f 必修-1：续保双写补紧急代数守卫（与 SetLevel :190-198、到期分支 :285-286 同构）。
                // 竞态：设备挂死→续保双写拖慢→RestoreDefault/Dispose 撞 250ms TryEnter 超时走无锁
                // 写 NORMAL→续保的 FAST 最后落地→_currentLevel 卡 MaxCooling、Dispose 不再写→
                // 进程退出风扇留 100%（24×7/强冷限时红线）。
                // 写前后比对紧急回落代数，期间发生回落即写 NORMAL 兜底（RestoreDefaultCore 不抛），
                // 超时置位如实暴露，跳过 _lastMaxRefresh 更新（不给挂死写续命）。
                // EnsureWrite 中途抛出时跳过收尾比对（FAST 未落地无 100% 风险），维持既有抛出契约。
                var generationBeforeRefresh = Volatile.Read(ref _emergencyGeneration);
                EnsureWrite(_transport.WriteMaxCooling(false), "强冷续保写 NORMAL");
                EnsureWrite(_transport.WriteMaxCooling(true), "强冷续保写 FAST");
                if (Volatile.Read(ref _emergencyGeneration) != generationBeforeRefresh)
                {
                    RestoreDefaultCore();
                    _maxCoolingTimedOut = true;
                    return;
                }

                _lastMaxRefresh = now;
            }

            return;
        }

        if (_currentLevel == FanLevel.DytcPerformance)
        {
            if (now < _lastDytcRefresh)
            {
                _lastDytcRefresh = now;
                return;
            }

            if (now - _lastDytcRefresh >= DytcRefreshInterval)
            {
                EnsureWrite(
                    _transport.SetDytcPerformance(EnergyDrvProtocol.DytcPerformanceSetRequest),
                    "DYTC 续保写性能档");
                _lastDytcRefresh = now;
            }
        }
    }

    /// <inheritdoc />
    public void RestoreDefault()
    {
        // t14 第三轮必修-2：急停钩子（CliCommands SetEmergencyRestore(controller.RestoreDefault)）
        // 与关机路径在挂死 IO 长持 _sync 时会被无界 lock 饿死——NORMAL 写不出、风扇留 FAST、
        // 进程退不出（拆「禁止任何形式的 24×7 死锁 100% 强冷」红线）。对齐看门狗模式：
        // TryEnter 限时拿锁，超时走代数式无锁写 NORMAL 兜底。
        // 不回归：不抛且幂等、闩锁语义、看门狗红线不变。
        if (!Monitor.TryEnter(_sync, WatchdogLockAcquireTimeout))
        {
            EmergencyRestoreWithoutLock();
            return;
        }

        try
        {
            // 评审必修（t14 必修-1）：已 Dispose 实例惰性——死实例不得与新实例抢写设备
            // （Dispose 换实例场景旧实例写 NORMAL 会打断新控制器强冷）。不回归：
            // RestoreDefault 不抛且幂等红线不变（惰性返回天然不抛）。
            if (_disposed)
            {
                return;
            }

            try
            {
                RestoreDefaultCore();
            }
            catch (Exception ex)
            {
                // 兜底路径不得抛：设备缺失/拔出时会失败，由调用方的直连 NORMAL 写或进程退出兜底。
                // 失败原因写入 LastWriteFailure，不再静默吞掉。
                _lastWriteFailure = $"退出兜底写设备异常：{ex.Message}";
            }

            _maxCoolingTimedOut = false;

            if (_currentLevel == FanLevel.MaxCooling)
            {
                // 回落未落到 EcAuto（写失败/设备拔出）：锁住续保并退避重试回落。
                // 覆盖安全超时路径与外部调用（遥测失效兜底）——写失败期不得每拍 EnsureWrite
                // 抛异常刷气球，设备恢复后也不得重拉 FAST 违背「离开强冷」意图。
                _maxCoolingRefreshLock = true;
                MaxCoolingRetryAfter = _time.GetUtcNow() + MaxCoolingRefreshInterval;
            }
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    /// <summary>RestoreDefault 的锁内核心（Tick 退避重试也走这里，不再重复加锁）。</summary>
    private void RestoreDefaultCore()
    {
        try
        {
            RestoreDefaultWrite();
        }
        catch (Exception ex)
        {
            _lastWriteFailure = $"退出兜底写设备异常：{ex.Message}";
        }

        _maxCoolingTimedOut = false;

        if (_currentLevel == FanLevel.MaxCooling)
        {
            _maxCoolingRefreshLock = true;
            MaxCoolingRetryAfter = _time.GetUtcNow() + MaxCoolingRefreshInterval;
        }
    }

    private void RestoreDefaultWrite()
    {
        if (!_transport.WriteMaxCooling(false))
        {
            RecordWriteFailure("退出兜底写强冷 NORMAL");
        }
        else
        {
            // 以最近一次成功写入为准：NORMAL 写成功才置 EcAuto，失败时保持先前档不虚报。
            _currentLevel = FanLevel.EcAuto;
            DisarmSafetyWatchdog();
        }

        // 初始档由 uint? 表达：null 时 RestoreDytcPerformance 不写任何 DYTC 值（只停续保）。
        if (!_transport.RestoreDytcPerformance(_initialDytcMode))
        {
            RecordWriteFailure("退出兜底写回 DYTC 初始档");
        }
    }

    private void EnsureWrite(bool succeeded, string operation)
    {
        if (succeeded)
        {
            return;
        }

        RecordWriteFailure(operation);
        throw new Win32Exception($"{operation}失败（设备写入返回失败）");
    }

    private void RecordWriteFailure(string operation) => _lastWriteFailure = $"{operation}失败（设备写入返回失败）";

    /// <summary>挂安全看门狗到强冷安全时限（一次性）；已到期/回拨由回调自行重挂。</summary>
    private void ArmSafetyWatchdog()
    {
        try
        {
            _safetyWatchdog?.Change(MaxCoolingSafetyTimeout, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // 评审必修（t14 必修-1）：与 Dispose 竞态时已释放定时器不得抛（入口守卫后本不可达，兜底防御）。
        }
    }

    /// <summary>解除安全看门狗（离开强冷即无 100% 风险面）。</summary>
    private void DisarmSafetyWatchdog()
    {
        try
        {
            _safetyWatchdog?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // 同上：释放竞态防御，不抛。
        }
    }

    /// <summary>
    /// 释放安全看门狗（集成评审修-1）：换超时重建控制器时旧实例必须收掉挂钟，
    /// 否则旧看门狗到点仍会经共享传输写 NORMAL/DYTC 与新控制器续保对打。
    /// 幂等；释放后残留触发的回调经 <see cref="_disposed"/> 自查直接退出。
    /// </summary>
    public void Dispose()
    {
        // t14 第三轮必修-2：挂死 IO 长持 _sync 时无界 lock 会让进程退不出（关机面同红线）。
        // TryEnter 限时拿锁，超时走代数式无锁写 NORMAL（退出兜底不留 FAST）后照常收挂钟。
        if (!Monitor.TryEnter(_sync, WatchdogLockAcquireTimeout))
        {
            if (!_disposed)
            {
                EmergencyNormalWriteWithoutLock();
                _disposed = true;
            }

            _safetyWatchdog?.Dispose();
            return;
        }

        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _safetyWatchdog?.Dispose();
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    /// <summary>
    /// 看门狗到点（独立于调用方 Tick，集成扫描 #66）：只做到期/退避回落与超时置位，
    /// 与 TickCore 的强冷到期分支同构，绝不重拉 FAST（24×7 红线）；续保仍归 Tick。
    /// 评审必修（t14 必修-3）：_sync 跨阻塞设备 IO 全程持有，锁内路径会被挂死 IO 饿死——
    /// TryEnter 限时拿锁，超时走无锁紧急回落，保证「Tick 线程挂死不得永久 100% 强冷」红线成立。
    /// </summary>
    private void SafetyWatchdogTick()
    {
        if (!Monitor.TryEnter(_sync, WatchdogLockAcquireTimeout))
        {
            // 挂死 IO 长持 _sync：无锁紧急兜底（评审必修-3）。
            EmergencyFallbackWithoutLock();
            return;
        }

        try
        {
            if (_disposed)
            {
                return;
            }

            if (_currentLevel != FanLevel.MaxCooling)
            {
                DisarmSafetyWatchdog();
                return;
            }

            var now = _time.GetUtcNow();

            if (_maxCoolingRefreshLock)
            {
                // 与 TickCore 闩锁分支同构：退避到期才重试回落，否则整拍零写。
                if (now >= MaxCoolingRetryAfter)
                {
                    RestoreDefaultCore();
                }

                // 与 TickCore 同构（评审必修）：到期就置位，不因自愈成功落 EcAuto 而吞掉超时事件。
                if (now >= MaxCoolingDeadline)
                {
                    _maxCoolingTimedOut = true;
                }
            }
            else if (now >= MaxCoolingDeadline)
            {
                // 与 TickCore 到期分支同构：到期兜底不抛；回落失败由 RestoreDefaultCore 置闩锁退避。
                RestoreDefaultCore();
                _maxCoolingTimedOut = true;
            }

            if (_currentLevel != FanLevel.MaxCooling)
            {
                DisarmSafetyWatchdog();
                return;
            }

            // 仍停在强冷（提前触发/回拨/回落失败）：按下一个有意义的时刻重挂兜底。
            var due = now < MaxCoolingDeadline
                ? MaxCoolingDeadline - now
                : _maxCoolingRefreshLock && MaxCoolingRetryAfter > now
                    ? MaxCoolingRetryAfter - now
                    : MaxCoolingRefreshInterval;
            _safetyWatchdog?.Change(due, Timeout.InfiniteTimeSpan);
        }
        finally
        {
            Monitor.Exit(_sync);
        }
    }

    /// <summary>
    /// 无锁紧急 NORMAL 写（看门狗/急停/关机三路共用，t14 第三轮必修-2）：先递增紧急回落代数
    /// 再写设备——让挂死写落地后的 SetLevel 收尾能观测到「写期间发生过紧急回落」，不得覆盖
    /// 回落结果（t14 第二轮必修-3）；失败记录到 <see cref="LastWriteFailure"/> 不抛。
    /// </summary>
    private void EmergencyNormalWriteWithoutLock()
    {
        Interlocked.Increment(ref _emergencyGeneration);

        try
        {
            if (!_transport.WriteMaxCooling(false))
            {
                RecordWriteFailure("紧急兜底写强冷 NORMAL");
            }
        }
        catch (Exception ex)
        {
            // 紧急路径不得抛；失败原因靠 LastWriteFailure 暴露，不静默吞掉。
            _lastWriteFailure = $"紧急兜底写设备异常：{ex.Message}";
        }
    }

    /// <summary>
    /// 无锁紧急兜底（评审必修-3）：_sync 被挂死设备 IO 长持时，只写 NORMAL 把风扇拉出 100%，
    /// 不碰 DYTC、不抛；状态标志无锁置位（bool/时间戳写撕裂风险可忽略，锁恢复后由到期/闩锁
    /// 分支自愈补齐语义），并重挂兜底防挂死写落地后回 FAST。超时事件如实置位
    /// （<see cref="MaxCoolingTimedOut"/>）。
    /// </summary>
    private void EmergencyFallbackWithoutLock()
    {
        if (_disposed)
        {
            return;
        }

        EmergencyNormalWriteWithoutLock();

        _maxCoolingTimedOut = true;
        _maxCoolingRefreshLock = true;
        MaxCoolingRetryAfter = _time.GetUtcNow() + MaxCoolingRefreshInterval;

        try
        {
            _safetyWatchdog?.Change(MaxCoolingRefreshInterval, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // 与 Dispose 竞态：已释放定时器不抛。
        }
    }

    /// <summary>
    /// RestoreDefault 拿不到锁时的无锁兜底（t14 第三轮必修-2）：与看门狗同构（代数式无锁写
    /// NORMAL + 闩锁 + 退避重挂），但超时标志按 RestoreDefault 合约清零——强冷不是因安全超时
    /// 被回落的，不得虚报超时事件。闩锁置位（回落结果无法在锁外核实）：锁恢复后到期/闩锁分支
    /// 自愈补齐（含 DYTC 恢复），期间续保不得重拉 FAST。
    /// </summary>
    private void EmergencyRestoreWithoutLock()
    {
        if (_disposed)
        {
            return;
        }

        EmergencyNormalWriteWithoutLock();

        _maxCoolingTimedOut = false;
        _maxCoolingRefreshLock = true;
        MaxCoolingRetryAfter = _time.GetUtcNow() + MaxCoolingRefreshInterval;

        try
        {
            _safetyWatchdog?.Change(MaxCoolingRefreshInterval, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException)
        {
            // 与 Dispose 竞态：已释放定时器不抛。
        }
    }
}

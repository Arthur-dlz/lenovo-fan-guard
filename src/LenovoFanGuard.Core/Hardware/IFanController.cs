namespace LenovoFanGuard.Core.Hardware;

/// <summary>风扇档位（补充约束 §2 三级分级策略）。</summary>
public enum FanLevel
{
    /// <summary>联想 EC 自主控制（强冷 NORMAL(0)），手动 Normal 模式使用。</summary>
    EcAuto = 0,

    /// <summary>DYTC 官方性能档（自动模式常驻底档，约 70%–85% 安全开度）。</summary>
    DytcPerformance = 1,

    /// <summary>除尘强冷满转（高温兜底或手动锁死，必须带限时）。</summary>
    MaxCooling = 2,
}

/// <summary>
/// 风扇控制器契约。实现见蓝图 Phase 1 的 <c>EnergyDrvFanController</c>。
/// 线程安全：实现必须允许 <see cref="SetLevel"/>/<see cref="Tick"/>/<see cref="RestoreDefault"/>
/// 被多线程并发调用（CLI 急停钩子线程、主循环、App 四路 EmergencyRestore），
/// 状态机（CurrentLevel/续保/deadline）不得因并发驱动而撕裂。
/// 生命周期：实现持有独立安全看门狗等后台资源，换实例（如重设安全超时重建控制器）前
/// 必须 <see cref="IDisposable.Dispose"/> 旧实例收掉挂钟，否则旧实例后台仍可能写设备
/// 与新实例对打；Dispose 必须幂等（集成评审修-1）。
/// </summary>
public interface IFanController : IDisposable
{
    /// <summary>当前实际档位（以最近一次成功写入为准）。</summary>
    FanLevel CurrentLevel { get; }

    /// <summary>强冷是否因安全超时被强制回落（最近一次 Tick/看门狗兜底/RestoreDefault 后有效）。</summary>
    bool MaxCoolingTimedOut { get; }

    /// <summary>强冷安全超时（默认 3h，允许 2–4h）。到期由实现内独立看门狗兜底回落，不依赖调用方 Tick（集成扫描 #66）。</summary>
    TimeSpan MaxCoolingSafetyTimeout { get; }

    /// <summary>最近一次写设备失败的说明；null 表示无失败。RestoreDefault 失败通道也走本属性。</summary>
    string? LastWriteFailure { get; }

    /// <summary>
    /// 强冷剩余安全时限：非 <see cref="FanLevel.MaxCooling"/> 返回 null，已到期返回
    /// <see cref="TimeSpan.Zero"/>。只读，不写设备，供仪表盘显示倒计时。
    /// </summary>
    TimeSpan? RemainingMaxCoolingTime { get; }

    /// <summary>
    /// 切换档位；实现负责 EC 翻转延迟（实测 100–200ms）容错。
    /// 写入失败时实现抛异常（不吞），此时 <see cref="CurrentLevel"/> 仍为上一次成功写入的值，
    /// 硬件可能已停在中途态——调用方必须把异常视为「档位未生效」并走安全兜底。
    /// </summary>
    void SetLevel(FanLevel level);

    /// <summary>
    /// 由调用方按固定间隔（CLI/托盘约 500ms–1s）驱动：强冷满 8.95s 续保一次、
    /// DYTC 满 30s 重发 SET、到达强冷安全时限强制回落。安全时限回落由实现内独立看门狗
    /// 兜底（挂钟到点即回落，不依赖本方法被调用；Tick 线程挂死不得永久 100% 强冷），
    /// 但 8.95s/30s 续保仍需本方法驱动——不调用本方法强冷不续保、DYTC 不续发。
    /// 最大 tick 间隔不得超过续保间隔量级（秒级）；安全超时（默认 3h）是回落兜底时限
    /// 不是驱动间隔——按 3h 驱动会断 8.95s/30s 续保致强冷失效。实现续保走 EnsureWrite，
    /// 写失败抛 <see cref="System.ComponentModel.Win32Exception"/>，
    /// 调用方需按「写失败即档位未生效」处理。
    /// </summary>
    void Tick();

    /// <summary>
    /// 强制回落 EC 自主控制（NORMAL(0)），用于退出/异常安全兜底。
    /// 实现必须幂等且<b>不得抛异常</b>（设备缺失/拔出时尽力而为，调用方的直连
    /// NORMAL 写或进程退出兜底接管），避免在 finally/catch 中掩盖原始异常。
    /// 失败时通过 <see cref="LastWriteFailure"/> 暴露（含 DYTC 初始档回写失败），
    /// 调用方可据此决定是否提示/重试——契约级失败通道不再只依赖实现类私有属性。
    /// DYTC 初始档回写由 <see cref="IEnergyDrvTransport.RestoreDytcPerformance(uint?)"/> 负责：
    /// 初始档以 <c>uint?</c> 表达；启动时 GET 没读到则为 null，不写任何 DYTC 值（只停续保）。
    /// </summary>
    void RestoreDefault();
}

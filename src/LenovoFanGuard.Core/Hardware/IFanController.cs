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
/// </summary>
public interface IFanController
{
    /// <summary>当前实际档位（以最近一次成功写入为准）。</summary>
    FanLevel CurrentLevel { get; }

    /// <summary>切换档位；实现负责 EC 翻转延迟（实测 100–200ms）容错。</summary>
    void SetLevel(FanLevel level);

    /// <summary>
    /// 强制回落 EC 自主控制（NORMAL(0)），用于退出/异常安全兜底。
    /// DYTC 初始档回写由 <see cref="IEnergyDrvTransport.RestoreDytcPerformance(uint)"/> 负责：
    /// 启动时 GET 读到初始档才写回；没读到则不写任何 DYTC 值（只停续保）。
    /// </summary>
    void RestoreDefault();
}

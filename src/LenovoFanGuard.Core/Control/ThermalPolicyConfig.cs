namespace LenovoFanGuard.Core.Control;

/// <summary>工作模式（蓝图 §3.2 三模式；档位语义按补充约束 §2 升级为三级）。</summary>
public enum ThermalMode
{
    /// <summary>自动温控：常驻 DYTC 性能档，≥高温阈值切强冷，≤低温阈值回落 DYTC。</summary>
    Auto = 0,

    /// <summary>手动锁死强冷：立即 FAST + 8.95s 续保，带安全超时（默认 3h）。</summary>
    ForceMax = 1,

    /// <summary>手动归还联想 EC 自主控制。</summary>
    Normal = 2,
}

/// <summary>
/// 温控策略配置（骨架契约；状态机实现见蓝图 Phase 1，持久化见蓝图 Phase 1）。
/// 默认值对齐《实机实测补充约束-2026-12-06.md》§2。
/// </summary>
public sealed class ThermalPolicyConfig
{
    public ThermalMode Mode { get; set; } = ThermalMode.Auto;

    /// <summary>高温触发阈值（°C），可配 75–80，默认 75。</summary>
    public int HighThresholdCelsius { get; set; } = 75;

    /// <summary>低温回落阈值（°C），可配 60–65，默认 60。</summary>
    public int LowThresholdCelsius { get; set; } = 60;

    /// <summary>高温持续秒数（迟滞防抖），默认 3。</summary>
    public int HighDwellSeconds { get; set; } = 3;

    /// <summary>低温持续秒数（迟滞防抖），默认 5。</summary>
    public int LowDwellSeconds { get; set; } = 5;

    /// <summary>
    /// 手动强制强冷的安全超时，默认 3 小时（允许 2–4h；状态机在开窗时读取并校验，
    /// 越界抛 <see cref="ArgumentOutOfRangeException"/>）。
    /// 默认值以 <see cref="ThermalPolicyConfigSanitizer.DefaultForceMaxTimeout"/> 为唯一来源（集成评审修-3）。
    /// </summary>
    public TimeSpan ForceMaxTimeout { get; set; } = ThermalPolicyConfigSanitizer.DefaultForceMaxTimeout;

    /// <summary>无管理员降级触发：GetSystemTimes CPU 占用率阈值（%），默认 85，可配。</summary>
    public int CpuUsageThresholdPercent { get; set; } = 85;

    /// <summary>是否启用后台挂机护航（必须含 ES_DISPLAY_REQUIRED）。</summary>
    public bool SleepGuardEnabled { get; set; }

    /// <summary>是否启用纯黑护屏。</summary>
    public bool BlackoutScreenEnabled { get; set; }

    /// <summary>是否抑制 PawnIO 缺失引导提示（「下次不再提示」），默认 false。</summary>
    public bool SuppressPawnIoPrompt { get; set; }
}

namespace LenovoFanGuard.Core.Power;

/// <summary>Windows <c>SetThreadExecutionState</c> 标志位（winnt.h）。</summary>
public static class ExecutionStateFlags
{
    /// <summary>ES_CONTINUOUS：其余标志持续生效，直到下次调用重置。</summary>
    public const uint EsContinuous = 0x80000000;

    /// <summary>ES_SYSTEM_REQUIRED：阻止系统进入睡眠。</summary>
    public const uint EsSystemRequired = 0x00000001;

    /// <summary>ES_DISPLAY_REQUIRED：阻止显示器息屏（阻断 S0 的 Event 506 必需）。</summary>
    public const uint EsDisplayRequired = 0x00000002;

    /// <summary>挂机护航组合：ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED。</summary>
    public const uint KeepAwake = EsContinuous | EsSystemRequired | EsDisplayRequired;

    /// <summary>释放护航：仅 ES_CONTINUOUS，交还系统默认息屏/睡眠策略。</summary>
    public const uint Release = EsContinuous;
}

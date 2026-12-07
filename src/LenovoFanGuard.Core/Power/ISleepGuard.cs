namespace LenovoFanGuard.Core.Power;

/// <summary>
/// 挂机护航契约。实现必须使用
/// <c>ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED</c>
/// （或等效 <c>PowerCreateRequest(PowerRequestDisplayRequired)</c>）阻断 S0 的 Event 506。
/// </summary>
public interface ISleepGuard : IDisposable
{
    /// <summary>护航是否处于生效状态。</summary>
    bool IsActive { get; }

    /// <summary>开启护航（幂等）。</summary>
    void Enable();

    /// <summary>关闭护航并释放系统执行状态（幂等）。</summary>
    void Disable();
}

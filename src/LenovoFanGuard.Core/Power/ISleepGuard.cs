namespace LenovoFanGuard.Core.Power;

/// <summary>
/// 挂机护航契约。实现必须使用
/// <c>ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED</c>
/// （或等效 <c>PowerCreateRequest(PowerRequestDisplayRequired)</c>）阻断 S0 的 Event 506。
/// <para>
/// 线程要求：实现允许有线程亲和。<see cref="ExecutionStateSleepGuard"/> 基于线程级的
/// <c>SetThreadExecutionState</c>，要求 <see cref="Enable"/>/<see cref="Disable"/>/<see cref="Dispose"/>
/// 在同一长期存活线程（通常是 UI 线程）调用，跨线程会抛 <see cref="InvalidOperationException"/>。
/// 调用方只依赖本接口时，必须假定可能存在该约束；换成线程无关实现（如 PowerCreateRequest）
/// 时并发要求由实现文档另行声明。
/// </para>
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

using LenovoFanGuard.Core.Power;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// ExecutionStateSleepGuard 契约：flags 组合、幂等、释放与 Dispose best-effort。
/// 使用 RecordingExecutionStateApi，不调用真实 SetThreadExecutionState。
/// </summary>
public sealed class SleepGuardTests
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;
    private const uint KeepAwake = 0x80000003;
    private const uint Release = 0x80000000;

    private sealed class RecordingExecutionStateApi : IExecutionStateApi
    {
        public List<uint> Calls { get; } = new();

        public bool ThrowOnRelease { get; set; }

        public bool ThrowOnEnable { get; set; }

        public void SetExecutionState(uint flags)
        {
            if (ThrowOnEnable && flags == ExecutionStateFlags.KeepAwake)
            {
                throw new InvalidOperationException("simulated enable failure");
            }

            if (ThrowOnRelease && flags == ExecutionStateFlags.Release)
            {
                throw new InvalidOperationException("simulated release failure");
            }

            Calls.Add(flags);
        }
    }

    [Fact]
    public void Enable_WhenApiThrows_PropagatesAndStaysInactive()
    {
        // Win32 失败不得把 IsActive 误报为 true：Enable 只在写入成功后置活跃。
        var api = new RecordingExecutionStateApi { ThrowOnEnable = true };
        using var guard = new ExecutionStateSleepGuard(api);

        Assert.Throws<InvalidOperationException>(() => guard.Enable());

        Assert.False(guard.IsActive);

        // 失败后未卡死：故障恢复后必须能正常启用。（原 Assert.Empty(api.Calls) 是同义反复——
        // fake 在 Calls.Add 前抛，Calls 恒空，锁不住任何行为。）
        api.ThrowOnEnable = false;
        guard.Enable();

        Assert.True(guard.IsActive);
        Assert.Equal(new[] { KeepAwake }, api.Calls);
    }

    [Fact]
    public void Enable_UsesContinuousSystemRequiredDisplayFlags()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);

        guard.Enable();

        Assert.True(guard.IsActive);
        Assert.Equal(new[] { KeepAwake }, api.Calls);
        Assert.Equal(KeepAwake, ExecutionStateFlags.KeepAwake);
        Assert.Equal(EsContinuous | EsSystemRequired | EsDisplayRequired, ExecutionStateFlags.KeepAwake);
        Assert.Equal(Release, ExecutionStateFlags.Release);
    }

    [Fact]
    public void Enable_IsIdempotent_OnlyCallsApiOnce()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);

        guard.Enable();
        guard.Enable();

        Assert.True(guard.IsActive);
        Assert.Single(api.Calls);
        Assert.Equal(KeepAwake, api.Calls[0]);
    }

    [Fact]
    public void Disable_UsesContinuousReleaseFlag_AndClearsActive()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();

        guard.Disable();

        Assert.False(guard.IsActive);
        Assert.Equal(new[] { KeepAwake, Release }, api.Calls);
        Assert.Equal(EsContinuous, api.Calls[^1]);
    }

    [Fact]
    public void Disable_WhenNotActive_DoesNotCallApi()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);

        guard.Disable();

        Assert.False(guard.IsActive);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void Disable_WhenApiThrows_PropagatesAndStaysActive_ThenRetryReleases()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();
        api.ThrowOnRelease = true;

        // 与 Dispose 的 best-effort 不同（异常不抛、直接 inactive）：Disable 是显式释放路径，
        // 失败必须让调用方知道，并保持 active 以便重试。异常在记录 Release 之前抛出，
        // 调用记录里不应出现 Release。
        Assert.Throws<InvalidOperationException>(() => guard.Disable());
        Assert.True(guard.IsActive);
        Assert.Equal(new[] { KeepAwake }, api.Calls);

        api.ThrowOnRelease = false;
        guard.Disable();

        Assert.False(guard.IsActive);
        Assert.Equal(new[] { KeepAwake, Release }, api.Calls);
    }

    [Fact]
    public void Dispose_WhenActive_ReleasesOnce()
    {
        var api = new RecordingExecutionStateApi();
        var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();

        guard.Dispose();

        Assert.False(guard.IsActive);
        Assert.Equal(new[] { KeepAwake, Release }, api.Calls);
    }

    [Fact]
    public void Dispose_WhenInactive_DoesNotCallApi()
    {
        var api = new RecordingExecutionStateApi();
        var guard = new ExecutionStateSleepGuard(api);

        guard.Dispose();

        Assert.False(guard.IsActive);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void Dispose_IsIdempotent_ReleasesOnce()
    {
        var api = new RecordingExecutionStateApi();
        var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();

        guard.Dispose();
        guard.Dispose();

        Assert.Equal(new[] { KeepAwake, Release }, api.Calls);
    }

    [Fact]
    public void Dispose_WhenReleaseThrows_DoesNotThrow_StaysInactive_AndLaterDisableIsNoOp()
    {
        var api = new RecordingExecutionStateApi();
        var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();
        api.ThrowOnRelease = true;

        var exception = Record.Exception(() => guard.Dispose());

        Assert.Null(exception);
        Assert.False(guard.IsActive);
        Assert.Single(api.Calls);
        Assert.Equal(KeepAwake, api.Calls[0]);

        guard.Disable();

        Assert.Single(api.Calls);
        Assert.Equal(KeepAwake, api.Calls[0]);
    }

    [Fact]
    public void AfterDispose_EnableThrowsObjectDisposed_AndDisableIsNoOp()
    {
        var api = new RecordingExecutionStateApi();
        var guard = new ExecutionStateSleepGuard(api);
        guard.Dispose();

        Assert.Throws<ObjectDisposedException>(() => guard.Enable());
        var exception = Record.Exception(() => guard.Disable());

        Assert.Null(exception);
        Assert.Empty(api.Calls);
    }

    [Fact]
    public void Enable_FromDifferentThread_ThrowsInvalidOperationException()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();

        var exception = CaptureOnOtherThread(() => guard.Enable());

        Assert.IsType<InvalidOperationException>(exception);
        Assert.True(guard.IsActive);
        Assert.Single(api.Calls);
    }

    [Fact]
    public void Disable_FromDifferentThread_ThrowsInvalidOperationException_AndKeepsActive()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();

        var exception = CaptureOnOtherThread(() => guard.Disable());

        Assert.IsType<InvalidOperationException>(exception);
        Assert.True(guard.IsActive);
        Assert.Equal(new[] { KeepAwake }, api.Calls);
    }

    [Fact]
    public void Dispose_FromDifferentThread_DoesNotThrow_AndKeepsActive()
    {
        // IDisposable 契约：Dispose 不得抛异常（避免 using/finally 掩盖原始异常）。
        // 跨线程 Dispose 只跳过（线程级执行状态由 OS 兜底清理），不覆盖状态。
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);
        guard.Enable();

        var exception = CaptureOnOtherThread(() => guard.Dispose());

        Assert.Null(exception);
        Assert.True(guard.IsActive);
        Assert.Equal(new[] { KeepAwake }, api.Calls);
    }

    [Fact]
    public void Enable_AfterDisable_ReenablesAndCallsKeepAwakeAgain()
    {
        var api = new RecordingExecutionStateApi();
        using var guard = new ExecutionStateSleepGuard(api);

        // 托盘反复开关护航：Disable 后再 Enable 必须重新下 KeepAwake，且状态回到活跃。
        guard.Enable();
        guard.Disable();
        guard.Enable();

        Assert.True(guard.IsActive);
        Assert.Equal(new[] { KeepAwake, Release, KeepAwake }, api.Calls);
    }

    /// <summary>
    /// 在确定性的新托管线程上执行 action 并捕获异常。
    /// 注意：xUnit 2.9 下 Task.Run 委托实测可能复用当前托管线程（test=7/worker=7），
    /// 不能用它模拟跨线程。
    /// </summary>
    private static Exception? CaptureOnOtherThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() => captured = Record.Exception(action));
        thread.Start();
        thread.Join();
        return captured;
    }
}

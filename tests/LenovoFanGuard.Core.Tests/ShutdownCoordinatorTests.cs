using LenovoFanGuard.Core.Control;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Control;

/// <summary>
/// 收尾闸门契约：注销/关机开始后 tick 与所有硬件改档写入立即停止，
/// 在飞写入先完成再返回，确保随后的 RestoreDefault(NORMAL/初始 DYTC) 不被覆盖。
/// 会话结束只冻结写入、不消耗关闭清理（避免 Shutdown 早退）。
/// </summary>
public sealed class ShutdownCoordinatorTests
{
    [Fact]
    public void InitialState_AllowsTimerTickAndHardwareWrite()
    {
        var coordinator = new ShutdownCoordinator();
        var ticks = 0;
        var writes = 0;

        Assert.False(coordinator.IsStopping);
        Assert.False(coordinator.ShouldSkipTimerTick);
        Assert.True(coordinator.TryRunTimerTick(() => ticks++));
        Assert.True(coordinator.TryRunHardwareWrite(() => writes++));
        Assert.Equal(1, ticks);
        Assert.Equal(1, writes);
    }

    [Fact]
    public void BeginSessionEnding_BlocksTimerTick()
    {
        var coordinator = new ShutdownCoordinator();
        var ticks = 0;

        coordinator.BeginSessionEnding();

        Assert.True(coordinator.IsSessionEnding);
        Assert.True(coordinator.ShouldSkipTimerTick);
        Assert.False(coordinator.TryRunTimerTick(() => ticks++));
        Assert.Equal(0, ticks);
    }

    [Fact]
    public void BeginSessionEnding_BlocksHardwareWrites()
    {
        var coordinator = new ShutdownCoordinator();
        var writes = 0;

        coordinator.BeginSessionEnding();

        // 代表菜单切档 / 改安全超时 / 安全超时回落等所有 App 侧改档入口。
        Assert.False(coordinator.TryRunHardwareWrite(() => writes++));
        Assert.Equal(0, writes);
    }

    [Fact]
    public void BeginSessionEnding_IsIdempotent()
    {
        var coordinator = new ShutdownCoordinator();

        coordinator.BeginSessionEnding();
        coordinator.BeginSessionEnding();

        Assert.True(coordinator.IsSessionEnding);
        Assert.False(coordinator.IsShuttingDown);
    }

    [Fact]
    public void BeginSessionEnding_DoesNotConsumeShutdownCleanup()
    {
        var coordinator = new ShutdownCoordinator();

        coordinator.BeginSessionEnding();

        // 会话结束不得短路 Shutdown()：清理仍须首次执行、第二次幂等。
        Assert.True(coordinator.TryBeginShutdown());
        Assert.False(coordinator.TryBeginShutdown());
    }

    [Fact]
    public void TryBeginShutdown_BlocksTimerTickAndWrites()
    {
        var coordinator = new ShutdownCoordinator();
        var actions = 0;

        Assert.True(coordinator.TryBeginShutdown());

        Assert.True(coordinator.IsShuttingDown);
        Assert.False(coordinator.TryRunTimerTick(() => actions++));
        Assert.False(coordinator.TryRunHardwareWrite(() => actions++));
        Assert.Equal(0, actions);
    }

    [Fact]
    public async Task BeginSessionEnding_WaitsForInFlightWrite()
    {
        var coordinator = new ShutdownCoordinator();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var inFlight = Task.Run(() => coordinator.TryRunHardwareWrite(() =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        }));

        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var ending = Task.Run(coordinator.BeginSessionEnding);
        // 在飞写入未结束前 BeginSessionEnding 必须返回不了。
        await Task.Delay(100);
        Assert.False(ending.IsCompleted);

        release.Set();
        await inFlight.WaitAsync(TimeSpan.FromSeconds(5));
        await ending.WaitAsync(TimeSpan.FromSeconds(5));

        var afterEnding = false;
        Assert.False(coordinator.TryRunHardwareWrite(() => afterEnding = true));
        Assert.False(afterEnding);
    }

    [Fact]
    public async Task TryBeginShutdown_WaitsForInFlightWrite()
    {
        var coordinator = new ShutdownCoordinator();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var inFlight = Task.Run(() => coordinator.TryRunTimerTick(() =>
        {
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        }));

        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        var shutdown = Task.Run(() => coordinator.TryBeginShutdown());
        await Task.Delay(100);
        Assert.False(shutdown.IsCompleted);

        release.Set();
        await inFlight.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(await shutdown.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(coordinator.TryRunTimerTick(() => { }));
    }

    [Fact]
    public void HardwareWrite_ExceptionReleasesGate_AndNextWriteRuns()
    {
        var coordinator = new ShutdownCoordinator();

        Assert.Throws<InvalidOperationException>(() =>
            coordinator.TryRunHardwareWrite(() => throw new InvalidOperationException("boom")));

        var ran = false;
        Assert.True(coordinator.TryRunHardwareWrite(() => ran = true));
        Assert.True(ran);
    }

    [Fact]
    public void NullActions_ThrowArgumentNullException()
    {
        var coordinator = new ShutdownCoordinator();

        Assert.Throws<ArgumentNullException>(() =>
        {
            coordinator.TryRunTimerTick(null!);
        });
        Assert.Throws<ArgumentNullException>(() =>
        {
            coordinator.TryRunHardwareWrite(null!);
        });
    }

    [Fact]
    public void BeginSessionEnding_AfterShutdown_IsSafeAndStillStopping()
    {
        var coordinator = new ShutdownCoordinator();
        Assert.True(coordinator.TryBeginShutdown());

        coordinator.BeginSessionEnding();

        Assert.True(coordinator.IsSessionEnding);
        Assert.True(coordinator.IsShuttingDown);
        Assert.True(coordinator.IsStopping);
        Assert.False(coordinator.TryBeginShutdown());
    }
}

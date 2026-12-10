using System.Runtime.Versioning;
using LenovoFanGuard.Core.Startup;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Startup;

/// <summary>
/// 限时外部命令契约（StartupTaskHelper 的 schtasks 执行路径下沉）：
/// 整个调用（启动、退出、stdout/stderr 读取）受超时预算约束并有界返回——
/// 进程已退出但后代占住管道导致读取永不 EOF 时不得无界阻塞；
/// 超时路径不得弃置在飞读任务（未观察异常/管道句柄泄漏来源）。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BoundedProcessRunnerTests
{
    [Fact]
    public void Run_CapturesExitCodeAndStdOut()
    {
        var result = BoundedProcessRunner.Run("cmd.exe", new[] { "/c", "echo hello" }, 10_000);

        Assert.NotNull(result);
        Assert.Equal(0, result.Value.ExitCode);
        Assert.Contains("hello", result.Value.StdOut);
    }

    [Fact]
    public async Task Run_ProcessHogsPipeAfterExit_ReturnsNullWithinTimeoutBudget()
    {
        // start /b 的孙进程继承 stdout/stderr 管道写端并长占不放：外层 cmd 立即退出，
        // WaitForExit 成功返回，但 ReadToEndAsync 永不 EOF——无界 GetResult() 会挂死调用方。
        var run = Task.Run(() => BoundedProcessRunner.Run(
            "cmd.exe",
            new[] { "/c", "start /b cmd /c ping -n 10 127.0.0.1" },
            1_000));

        var completed = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.True(
            completed == run,
            "Run 必须在超时预算内有界返回，不得被管道读取无界阻塞");
        Assert.Null(await run);
    }

    [Fact]
    public async Task Run_ProcessNeverExits_TimesOutAndReturnsNull()
    {
        var run = Task.Run(() => BoundedProcessRunner.Run(
            "cmd.exe",
            new[] { "/c", "ping -n 10 127.0.0.1" },
            1_000));

        var completed = await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(15)));
        Assert.True(completed == run);
        Assert.Null(await run);
    }
}

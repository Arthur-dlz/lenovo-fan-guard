using System.Diagnostics;

namespace LenovoFanGuard.Core.Startup;

/// <summary>
/// 限时执行外部命令并收集输出：启动、进程退出、stdout/stderr 读取全部受同一超时预算约束，
/// 超时/失败一律返回 null，不抛给调用方、不弃置在飞读任务（未观察异常与管道句柄泄漏的来源）。
/// </summary>
public static class BoundedProcessRunner
{
    /// <summary>
    /// 无 shell 启动 <paramref name="fileName"/>；失败/超时返回 null。
    /// 保证有界返回：即使进程已退出但后代占住管道导致读取永不 EOF，也不会超过
    /// <paramref name="timeoutMilliseconds"/> 预算（外加收尾清理的短暂宽限）。
    /// </summary>
    public static (int ExitCode, string StdOut, string StdErr)? Run(
        string fileName,
        IEnumerable<string> arguments,
        int timeoutMilliseconds)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(arguments);

        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            // 兜底观察器：任何提前返回路径都不裸弃读任务，避免未观察任务异常。
            ObserveFaults(stdout);
            ObserveFaults(stderr);

            // 同一超时预算罩住「进程退出」与「管道读取」两段：进程退出但后代占住管道时
            // ReadToEndAsync 不会 EOF，若在此无界 GetResult() 将挂死调用方。
            var deadline = Environment.TickCount64 + Math.Max(0, timeoutMilliseconds);
            if (!process.WaitForExit(timeoutMilliseconds)
                || !WaitForReads(stdout, stderr, (int)Math.Max(0, deadline - Environment.TickCount64)))
            {
                KillAndDrain(process, stdout, stderr);
                return null;
            }

            return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
        }
        catch
        {
            return null;
        }
    }

    private static bool WaitForReads(Task stdout, Task stderr, int remainingMilliseconds)
    {
        try
        {
            return Task.WhenAll(stdout, stderr).Wait(remainingMilliseconds);
        }
        catch
        {
            // 读取任务失败（流被释放等）按未完成处理，交由超时清理路径。
            return false;
        }
    }

    private static void KillAndDrain(Process process, Task stdout, Task stderr)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch
        {
            // 已退出/无法终止时忽略（如进程已退出、孙进程仍在）。
        }

        // 弃置在飞读任务会让 using 释放流与读取竞态并产生未观察异常：
        // 短预算收尾；仍未结束则由 ObserveFaults 兜底观察，绝不裸弃。
        try
        {
            Task.WhenAll(stdout, stderr).Wait(TimeSpan.FromSeconds(1));
        }
        catch
        {
            // 读任务随杀进程/流释放而失败属预期，已在此观察。
        }
    }

    private static void ObserveFaults(Task task) =>
        task.ContinueWith(
            static t => _ = t.Exception,
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}

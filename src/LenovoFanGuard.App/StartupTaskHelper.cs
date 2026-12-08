using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace LenovoFanGuard.App;

/// <summary>Tray 一次注册/移除计划任务的结果；Registered 为该次操作后的最终状态。</summary>
internal readonly record struct StartupTaskResult(bool Success, bool Registered, string Message);

/// <summary>
/// 开机静默自启助手：通过 <c>schtasks.exe /Create /XML</c> 注册登录触发的计划任务
/// （LogonTrigger + InteractiveToken + HighestAvailable），配合 app.manifest 的
/// requireAdministrator 实现登录后以管理员身份静默启动、不弹 UAC。
/// 不调 COM、不写注册表；全部外部调用带 10s 超时并转为结果对象，不抛给 UI。
/// </summary>
internal static class StartupTaskHelper
{
    internal const string TaskName = "LenovoFanGuard-Autostart";

    private const int SchtasksTimeoutMilliseconds = 10_000;

    /// <summary>已注册返回 true；查询失败（任务不存在、无权限）一律返回 false。</summary>
    public static bool IsRegistered()
        => Execute("/Query", "/TN", TaskName, "/FO", "LIST") is { ExitCode: 0 };

    /// <summary>已注册则移除，否则注册；返回操作结果与会话后的最终状态。</summary>
    public static StartupTaskResult Toggle()
        => IsRegistered() ? TryRemove() : TryRegister();

    private static StartupTaskResult TryRegister()
    {
        var executable = ResolveExecutablePath(out var error);
        if (executable is null)
        {
            return new StartupTaskResult(false, false, error ?? "无法定位当前可执行文件，未注册自启任务。");
        }

        var tempPath = Path.GetTempFileName();
        try
        {
            // 计划任务 XML 用 UTF-16（带 BOM）+ encoding="UTF-16"，schtasks 按声明解析。
            File.WriteAllText(tempPath, BuildTaskXml(executable), Encoding.Unicode);
            var result = Execute("/Create", "/TN", TaskName, "/XML", tempPath, "/F");
            return result is { ExitCode: 0 }
                ? new StartupTaskResult(
                    true,
                    true,
                    $"已注册开机静默自启任务 {TaskName}（登录时以最高权限启动，无 UAC 弹窗）。")
                : new StartupTaskResult(false, IsRegistered(), DescribeFailure("注册失败", result));
        }
        finally
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
                // 临时文件清理失败不影响结果。
            }
        }
    }

    private static StartupTaskResult TryRemove()
    {
        var result = Execute("/Delete", "/TN", TaskName, "/F");
        return result is { ExitCode: 0 }
            ? new StartupTaskResult(true, false, $"已移除开机自启任务 {TaskName}。")
            : new StartupTaskResult(false, IsRegistered(), DescribeFailure("移除失败", result));
    }

    private static string? ResolveExecutablePath(out string? error)
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = Process.GetCurrentProcess().MainModule?.FileName;
        }

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "无法定位当前可执行文件路径，未注册自启任务。";
            return null;
        }

        if (string.Equals(Path.GetFileName(path), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            error = "当前由 dotnet.exe 承载，拒绝注册无参数自启任务；请从发布后的 LenovoFanGuard.App.exe 启动后再设置。";
            return null;
        }

        error = null;
        return Path.GetFullPath(path);
    }

    private static string BuildTaskXml(string executable)
    {
        var user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name) ?? string.Empty;
        var command = SecurityElement.Escape(executable) ?? string.Empty;

        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{command}</Command>
    </Exec>
  </Actions>
</Task>
""";
    }

    /// <summary>无 shell 启动 schtasks；失败/超时返回 null，不抛异常。</summary>
    private static (int ExitCode, string StdOut, string StdErr)? Execute(params string[] arguments)
    {
        // CreateProcess 的裸名搜索序包含应用目录与当前目录（排在 System32 之前），
        // 而本进程恒以管理员令牌运行；必须用 System32 绝对路径，避免同名 exe 劫持提权。
        var systemDirectory = Environment.SystemDirectory;
        if (string.IsNullOrWhiteSpace(systemDirectory))
        {
            return null;
        }

        var schtasksPath = Path.Combine(systemDirectory, "schtasks.exe");
        if (!File.Exists(schtasksPath))
        {
            return null;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = schtasksPath,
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
            if (!process.WaitForExit(SchtasksTimeoutMilliseconds))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // 已退出/无法终止时忽略。
                }

                return null;
            }

            return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
        }
        catch
        {
            return null;
        }
    }

    private static string DescribeFailure(string prefix, (int ExitCode, string StdOut, string StdErr)? result)
    {
        if (result is not { } value)
        {
            return $"{prefix}：无法启动 schtasks.exe 或执行超时。";
        }

        var detail = (string.IsNullOrWhiteSpace(value.StdErr) ? value.StdOut : value.StdErr).Trim();
        if (detail.Length > 300)
        {
            detail = detail[..300];
        }

        return $"{prefix}（schtasks 退出码 {value.ExitCode}）：{(detail.Length == 0 ? "无输出" : detail)}";
    }
}

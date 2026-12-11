using System.Diagnostics;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using LenovoFanGuard.Core.Startup;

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

        var userId = WindowsIdentity.GetCurrent().Name;
        // 暂存文件必须落在仅 SYSTEM/Administrators 可改的收紧目录（非 %TEMP%）：
        // %TEMP% 同用户 Medium IL 可写/可 unlink 替换，写入到 schtasks /XML 读取之间的
        // TOCTOU 窗口会把 <Command> 篡改成任意程序并以 HighestAvailable 持久化。
        var tempPath = SecureStagingFile.TryCreate("autostart");
        if (tempPath is null)
        {
            return new StartupTaskResult(false, IsRegistered(), "无法创建收紧 ACL 的暂存文件，未注册自启任务。");
        }

        try
        {
            // 计划任务 XML 用 UTF-16（带 BOM）+ encoding="UTF-16"，schtasks 按声明解析。
            File.WriteAllText(
                tempPath,
                StartupTaskXml.Build(executable, userId),
                Encoding.Unicode);
            var result = Execute("/Create", "/TN", TaskName, "/XML", tempPath, "/F");
            return result is { ExitCode: 0 }
                ? new StartupTaskResult(
                    true,
                    true,
                    $"已注册开机静默自启任务 {TaskName}（用户 {userId}，程序 {executable}；" +
                    "登录时以最高权限启动，无 UAC 弹窗）。")
                : new StartupTaskResult(false, IsRegistered(), DescribeFailure("注册失败", result));
        }
        finally
        {
            SecureStagingFile.TryDelete(tempPath);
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

        // 用户可写目录（Downloads 便携解压）注册 HighestAvailable 自启构成提权缺口：
        // 中完整性用户可替换 exe，计划任务以管理员令牌执行。拒绝非管理员不可写目录。
        // t13 口径保留：立即目录全量写类权利判定（WriteData/AppendData 也算——真用户可写目录仍拒）。
        if (IsDirectoryUserWritable(Path.GetDirectoryName(path)))
        {
            error = "可执行文件所在目录对普通用户可写（如 Downloads），拒绝注册自启任务；请先安装到 Program Files 等管理员目录。";
            return null;
        }

        // t14 第二轮必修-2：只查 exe 立即目录不够——祖先目录留 DELETE/DELETE_CHILD 仍可换目录
        // 重植恶意 exe 后由 HighestAvailable 拉起（提权 TOCTOU）。改查自身→祖先全链，任一环可写
        // 即拒（UserWritableAcl.IsAncestryUserWritable，空路径/异常 fail-close）。
        // t14 第三轮必修-1：祖先链换目录能力判定用专用掩码（只算 DELETE/DELETE_CHILD/WRITE_DAC/
        // TAKE_OWNERSHIP）并跳过卷根、滤 InheritOnly——卷根默认 ACL 的 Authenticated Users:(AD)、
        // (OI)(CI)(IO)(M) 曾把 Program Files 等任意 C:\ 安装误判可写全灭。立即目录/exe 文件仍用
        // 全量掩码（t13 语义不回归）。
        // notCovered：App 无测试工程，本接线无法自动化验证；谓词本体由 Core.Tests 覆盖。
        if (UserWritableAcl.IsAncestryUserWritable(
                Path.GetDirectoryName(path) ?? string.Empty,
                dir => IsDirectoryUserWritable(dir, UserWritableAcl.AncestrySwapRights)))
        {
            error = "可执行文件祖先目录可被普通用户换目录重植，拒绝注册自启任务；请先安装到 Program Files 等管理员目录。";
            return null;
        }

        // exe 自身 ACL 同口径核查（t13 必修-2）：目录收紧但 exe 文件留用户写 ACE 仍可替换。
        if (IsFileUserWritable(path))
        {
            error = "可执行文件自身对普通用户可写，拒绝注册自启任务；请先收紧文件 ACL 或重新安装到管理员目录。";
            return null;
        }

        error = null;
        return Path.GetFullPath(path);
    }

    /// <summary>判定目录是否对非管理员用户可写（Everyone/Users/Authenticated Users/当前用户 SID 有写权）。
    /// <paramref name="writableRights"/> 缺省全量写类权利；祖先链场景传 UserWritableAcl.AncestrySwapRights。</summary>
    private static bool IsDirectoryUserWritable(string? directory, FileSystemRights? writableRights = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return true;
        }

        try
        {
            var acl = new DirectoryInfo(directory).GetAccessControl();
            // t13 评审修-2：User+Groups 全量令牌组比对，INTERACTIVE 等令牌组写命中同判可写。
            var identity = WindowsIdentity.GetCurrent();
            return UserWritableAcl.IsUserWritable(acl, identity.User, identity.Groups?.OfType<SecurityIdentifier>(), writableRights);
        }
        catch
        {
            // ACL 读不到视为不可写（fail-safe：不注册）。
            return true;
        }
    }

    /// <summary>判定 exe 自身是否对非管理员用户可写（与目录核查同谓词、同 fail-safe 口径）。</summary>
    private static bool IsFileUserWritable(string file)
    {
        try
        {
            var acl = new FileInfo(file).GetAccessControl();
            var identity = WindowsIdentity.GetCurrent();
            return UserWritableAcl.IsUserWritable(acl, identity.User, identity.Groups?.OfType<SecurityIdentifier>());
        }
        catch
        {
            // 与目录核查同口径：ACL 读不到/判定抛按可写处理（fail-safe：不注册）。
            return true;
        }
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

        // 启动、退出与 stdout/stderr 读取统一由限时执行器约束（10s 预算），
        // 不在此处裸读管道。
        return BoundedProcessRunner.Run(schtasksPath, arguments, SchtasksTimeoutMilliseconds);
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

using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LenovoFanGuard.Core.Startup;

/// <summary>
/// 暂存文件提供方：把「写入 → 外部工具按路径读取」的中转文件放进仅 SYSTEM/Administrators
/// 可改的专属目录（ProgramData\LenovoFanGuard\Staging），闭合 %TEMP% 的 TOCTOU 窗口——
/// 同用户 Medium IL 对 %TEMP% 既有写权、也可凭目录 DELETE_CHILD unlink 同名替换，
/// 只收紧文件 ACL 挡不住替换；故位置必须离开 %TEMP%，且目录/文件 DACL 均关闭继承、
/// 清除全部预置显式规则（防预建目录留攻击 ACE）、仅保留 SYSTEM 与 Administrators。
/// 目录收紧必须先于文件创建（防创建窗口内被 unlink/替换），调用方写入内容必须发生在
/// 收紧之后（写前收紧）；调用方需具备收紧后目录的写权限（App 恒 admin 满足，
/// 非 admin 调用方 fail-safe 返回 null）。
/// </summary>
[SupportedOSPlatform("windows")]
public static class SecureStagingFile
{
    /// <summary>固定暂存根目录：CommonApplicationData\LenovoFanGuard\Staging（非 %TEMP%）。</summary>
    public static string StagingRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "LenovoFanGuard",
        "Staging");

    /// <summary>
    /// 在固定暂存根下创建收紧 ACL 的暂存文件，返回完整路径；失败返回 null，不抛。
    /// 先收紧 LenovoFanGuard 父目录（防攻击者预建/替换 Staging 目录本身），再走 TryCreateIn。
    /// </summary>
    public static string? TryCreate(string prefix)
    {
        try
        {
            return TryCreateAt(StagingRoot, prefix);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// TryCreate 主体（供测试与 TryCreate 共用）：parent CreateDirectory + 收紧后，走 TryCreateIn。
    /// parent 若为 reparse point（junction/symlink）直接拒绝——防 Medium IL 预建 junction
    /// 把 ProgramData\LenovoFanGuard 指向可控目录。
    /// </summary>
    internal static string? TryCreateAt(string root, string prefix)
    {
        var parent = Directory.GetParent(root);
        if (parent is not null)
        {
            Directory.CreateDirectory(parent.FullName);
            if (IsReparsePoint(parent.FullName)) return null;
            Harden(new DirectoryInfo(parent.FullName));
        }

        return TryCreateIn(root, prefix);
    }

    /// <summary>判定路径是否为 reparse point（junction/symlink 等）。</summary>
    internal static bool IsReparsePoint(string path)
        => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    /// <summary>
    /// 在 <paramref name="root"/> 下创建收紧 ACL 的暂存文件，返回完整路径；失败返回 null，不抛。
    /// 顺序：先收紧目录（清预置显式规则，防创建窗口内被 unlink/替换），再建空占位文件，
    /// 最后收紧文件；内容写入由调用方在收紧后进行（写前收紧）。
    /// </summary>
    public static string? TryCreateIn(string root, string prefix)
        => TryCreateIn(root, prefix, Harden);

    /// <summary>
    /// TryCreateIn 主体（供测试注入 harden 委托）；公开入口委托真实 Harden，行为等价。
    /// </summary>
    internal static string? TryCreateIn(string root, string prefix, Action<FileSystemInfo> harden)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        string? path = null;
        try
        {
            Directory.CreateDirectory(root);
            if (IsReparsePoint(root)) return null;
            harden(new DirectoryInfo(root));

            // 目录已收紧（仅 SYSTEM/Administrators 可写）：非 admin 调用方到此为止返回 null。
            path = Path.Combine(root, $"{prefix}-{Guid.NewGuid():N}.xml");
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
            }

            harden(new FileInfo(path));

            return path;
        }
        catch
        {
            // Harden 在占位文件创建后失败时不能留占位泄漏；TryDelete 失败不抛。
            if (path is not null) TryDelete(path);
            return null;
        }
    }

    /// <summary>删除暂存文件；best-effort，不抛。</summary>
    public static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // best-effort。
        }
    }

    private static void Harden(FileSystemInfo info)
    {
        // 阶段A：现行 DACL 收紧持久化（防创建窗口内被 unlink/替换）。
        ApplyRestriction(info);

        // 阶段B：重新读取→再收紧（清阶段间回填的攻击 ACE）→夺回 owner→持久化。
        // 对象 owner 隐含 READ_CONTROL+WRITE_DAC，可绕过 DACL 把 FullControl ACE 加回、
        // 恢复 DELETE_CHILD 的 unlink/替换窗口；必须夺回 owner 到 BUILTIN\Administrators
        // （elevated 进程持 SeRestorePrivilege 可设他人 owner）。任一失败向上抛，
        // 由调用方 catch 转 fail-safe null——owner 夺不回的路径绝不外发。
        var security = ReadSecurity(info);
        RestrictToSystemAndAdministrators(
            security,
            info is DirectoryInfo
                ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
                : InheritanceFlags.None);
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        WriteSecurity(info, security);
    }

    private static void ApplyRestriction(FileSystemInfo info)
    {
        var security = ReadSecurity(info);
        RestrictToSystemAndAdministrators(
            security,
            info is DirectoryInfo
                ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
                : InheritanceFlags.None);
        WriteSecurity(info, security);
    }

    private static FileSystemSecurity ReadSecurity(FileSystemInfo info) => info switch
    {
        FileInfo file => (FileSystemSecurity)file.GetAccessControl(),
        DirectoryInfo directory => directory.GetAccessControl(),
        _ => throw new ArgumentOutOfRangeException(nameof(info)),
    };

    private static void WriteSecurity(FileSystemInfo info, FileSystemSecurity security)
    {
        switch (info)
        {
            case FileInfo file:
                file.SetAccessControl((FileSecurity)security);
                break;
            case DirectoryInfo directory:
                directory.SetAccessControl((DirectorySecurity)security);
                break;
        }
    }

    private static void RestrictToSystemAndAdministrators(
        FileSystemSecurity security,
        InheritanceFlags inheritFlags)
    {
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

        // 清掉全部已存在的显式规则：SetAccessRuleProtection 只剥继承 ACE，
        // 预建目录里攻击者留的显式 FullControl（持 DELETE_CHILD）会保留下来，
        // 「写入→schtasks /XML 读取」窗口仍可 unlink/同名替换暂存文件。
        var existing = security
            .GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .ToList();
        foreach (var rule in existing)
        {
            security.RemoveAccessRuleSpecific(rule);
        }

        foreach (var sid in new[]
        {
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
        })
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                inheritFlags,
                PropagationFlags.None,
                AccessControlType.Allow));
        }
    }
}

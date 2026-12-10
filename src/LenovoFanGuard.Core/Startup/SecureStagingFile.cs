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
/// 仅保留 SYSTEM 与 Administrators。调用方写入内容必须发生在本类收紧 ACL 之后（写前收紧）。
/// </summary>
[SupportedOSPlatform("windows")]
public static class SecureStagingFile
{
    /// <summary>固定暂存根目录：CommonApplicationData\LenovoFanGuard\Staging（非 %TEMP%）。</summary>
    public static string StagingRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "LenovoFanGuard",
        "Staging");

    /// <summary>在固定暂存根下创建收紧 ACL 的暂存文件，返回完整路径；失败返回 null，不抛。</summary>
    public static string? TryCreate(string prefix) => TryCreateIn(StagingRoot, prefix);

    /// <summary>
    /// 在 <paramref name="root"/> 下创建收紧 ACL 的暂存文件，返回完整路径；失败返回 null，不抛。
    /// 顺序：先建空占位文件，再收紧文件与目录 DACL——收紧后的目录对非 SYSTEM/Administrators
    /// 主体不可写，顺序不能反；占位文件尚无内容，篡改无意义，真正的内容写入发生在收紧之后。
    /// </summary>
    public static string? TryCreateIn(string root, string prefix)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);

        try
        {
            Directory.CreateDirectory(root);

            var path = Path.Combine(root, $"{prefix}-{Guid.NewGuid():N}.xml");
            using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
            }

            var fileInfo = new FileInfo(path);
            var fileSecurity = fileInfo.GetAccessControl();
            RestrictToSystemAndAdministrators(fileSecurity, InheritanceFlags.None);
            fileInfo.SetAccessControl(fileSecurity);

            var directoryInfo = new DirectoryInfo(root);
            var directorySecurity = directoryInfo.GetAccessControl();
            RestrictToSystemAndAdministrators(
                directorySecurity,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
            directoryInfo.SetAccessControl(directorySecurity);

            return path;
        }
        catch
        {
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

    private static void RestrictToSystemAndAdministrators(
        FileSystemSecurity security,
        InheritanceFlags inheritFlags)
    {
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);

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

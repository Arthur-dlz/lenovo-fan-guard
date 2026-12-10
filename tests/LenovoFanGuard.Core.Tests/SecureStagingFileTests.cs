using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using LenovoFanGuard.Core.Startup;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Startup;

/// <summary>
/// 暂存文件安全契约（StartupTaskHelper 计划任务 XML 落盘路径）：
/// 暂存文件必须位于仅 SYSTEM/Administrators 可改的位置且写前收紧 ACL——
/// %TEMP% 同用户 Medium IL 既可写又可 unlink 同名替换（目录 DELETE_CHILD），
/// 「写入→schtasks /XML 读取」之间的 TOCTOU 窗口会构成中完整性→高完整性提权持久化面。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SecureStagingFileTests
{
    [Fact]
    public void StagingRoot_IsUnderCommonApplicationData_NotTemp()
    {
        var root = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(SecureStagingFile.StagingRoot));
        var common = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)));
        var tempRoot = Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(Path.GetTempPath()));

        Assert.StartsWith(common, root, StringComparison.OrdinalIgnoreCase);
        Assert.False(
            root.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase),
            $"暂存根不得位于 %TEMP% 下：{root}");
    }

    [Fact]
    public void TryCreateIn_ClearsPreexistingExplicitAces()
    {
        // 攻击链场景：Medium IL 用户凭 ProgramData 默认权预建目录并给自己留显式
        // FullControl ACE（保留 DELETE_CHILD）——收紧必须清掉显式规则，否则
        // 「写入→schtasks /XML 读取」窗口仍可 unlink/同名替换暂存 XML（TOCTOU 提权）。
        var root = Path.Combine(Path.GetTempPath(), "sfs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var directoryInfo = new DirectoryInfo(root);
        var originalAcl = directoryInfo.GetAccessControl();
        try
        {
            // 预置「攻击者」显式 ACE（以当前用户模拟）。
            var tampered = directoryInfo.GetAccessControl();
            tampered.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
            directoryInfo.SetAccessControl(tampered);

            SecureStagingFile.TryCreateIn(root, "test");

            // 无论调用方权限如何：目录收紧后不得残留任何显式攻击 ACE。
            AssertHardened(directoryInfo.GetAccessControl());
        }
        finally
        {
            directoryInfo.SetAccessControl(originalAcl);
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch
            {
                // 清理失败不影响断言结果。
            }
        }
    }

    [Fact]
    public void TryCreateIn_HardensAclAndBlocksFurtherWrites()
    {
        // 自建可写根做试验田：收紧后仅 SYSTEM/Administrators 可改（测试进程自身也被拒），
        // 故收尾先恢复目录旧 ACL 再递归删除，保证测试可重复跑、不留垃圾。
        var root = Path.Combine(Path.GetTempPath(), "sfs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var directoryInfo = new DirectoryInfo(root);
        var originalAcl = directoryInfo.GetAccessControl();
        try
        {
            var path = SecureStagingFile.TryCreateIn(root, "test");
            var isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent())
                .IsInRole(WindowsBuiltInRole.Administrator);

            if (isAdmin)
            {
                Assert.NotNull(path);

                // 收紧目录后测试进程无列目录权（FileInfo.Exists 会静默 false，属信息隐藏而非缺陷）；
                // 存在性由 GetAccessControl 隐含验证：文件不存在会抛 FileNotFoundException。
                var fileInfo = new FileInfo(path!);
                AssertHardened(fileInfo.GetAccessControl());
                AssertHardened(directoryInfo.GetAccessControl());

                // 提权 admin（CI windows-latest runner 常态，令牌含 BuiltinAdministratorsSid，
                // 恰在 DACL 允许列）→ 按 DACL 放行，写入成功才是预期。
                File.WriteAllText(path!, "allowed-for-administrators");
            }
            else
            {
                // 目录收紧先于文件创建：非 admin 调用方在收紧后的目录建不了文件，
                // 必须 fail-safe 返回 null 不抛（App 恒 admin，功能不受影响）。
                Assert.Null(path);
                AssertHardened(directoryInfo.GetAccessControl());
            }
        }
        finally
        {
            directoryInfo.SetAccessControl(originalAcl);
            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch
            {
                // 清理失败不影响断言结果。
            }
        }
    }

    private static void AssertHardened(FileSystemSecurity security)
    {
        Assert.True(security.AreAccessRulesProtected, "ACL 继承必须关闭（拒绝继承注入）");

        var rules = security
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(r => r.AccessControlType == AccessControlType.Allow)
            .ToList();
        Assert.All(rules, r => Assert.False(r.IsInherited, "不允许继承来的规则"));

        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var sids = rules.Select(r => (SecurityIdentifier)r.IdentityReference).ToHashSet();
        Assert.Contains(system, sids);
        Assert.Contains(admins, sids);
        Assert.All(
            sids,
            sid => Assert.True(
                sid == system || sid == admins,
                $"ACL 不允许的主体：{sid}"));
    }
}

using System.Diagnostics;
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

            var path = SecureStagingFile.TryCreateIn(root, "test");
            var isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent())
                .IsInRole(WindowsBuiltInRole.Administrator);

            if (isAdmin)
            {
                // 残留-4：静默返 null 的回归抓不到——提权分支必须断言返回值非空。
                // owner 逃逸不在本用例覆盖，由 TryCreateIn_OwnerReclaimed_AdminsOrSystem 锁死。
                Assert.NotNull(path);
            }
            else
            {
                Assert.Null(path);
            }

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

    [Fact]
    public void TryCreateIn_OwnerReclaimed_AdminsOrSystem()
    {
        // 残留-1：对象 owner 隐含 READ_CONTROL+WRITE_DAC，可绕过 DACL 把 FullControl ACE
        // 加回、恢复 DELETE_CHILD 的 unlink/替换窗口。Harden 必须夺回 owner 到
        // BUILTIN\Administrators 或 SYSTEM，杜绝 owner 逃逸。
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
                AssertOwnerReclaimed(directoryInfo.GetAccessControl());
                var fileInfo = new FileInfo(path!);
                AssertOwnerReclaimed(fileInfo.GetAccessControl());
            }
            else
            {
                // 非 admin：fail-safe null 不抛；owner 夺不回的路径绝不外发。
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

    [Fact]
    public void TryCreateIn_HardenFailure_LeavesNoPlaceholder()
    {
        // 残留-3：Harden(new FileInfo(path)) 在占位文件创建后抛出时，catch 不清理会永久残留。
        // 注入假 hardener（DirectoryInfo 不动、FileInfo 抛 IOException）模拟「目录收紧成功、
        // 文件收紧失败」——catch 必须 TryDelete 占位，root 下零文件。
        var root = Path.Combine(Path.GetTempPath(), "sfs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var path = SecureStagingFile.TryCreateIn(root, "test", info =>
            {
                if (info is FileInfo) throw new IOException("injected harden failure");
                // DirectoryInfo：no-op。
            });

            Assert.Null(path);
            Assert.Empty(Directory.GetFiles(root));
        }
        finally
        {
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
    public void TryCreateIn_RejectsReparsePointRoot()
    {
        // 残留-2：暂存路径纯按名字解析、无 reparse point 检查——Medium IL 用户可预建
        // junction 把 Staging 指向可控目录，XML 写进攻击者目录。CreateDirectory 后
        // 必须检测 root 为 reparse point 即拒（返 null），且 target 零写入（含 ACL 不动）。
        var baseDir = Path.Combine(Path.GetTempPath(), "sfs-test-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(baseDir, "target");
        var link = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(target);
        var targetInfo = new DirectoryInfo(target);
        var targetAclBefore = targetInfo.GetAccessControl()
            .GetSecurityDescriptorSddlForm(AccessControlSections.All);

        if (!TryCreateDirectoryLink(link, target))
        {
            // 造不出真 junction/symlink：降级只跑谓词单测，真 junction 行为面 notCovered。
            Directory.Delete(baseDir, recursive: true);
            return;
        }

        try
        {
            var path = SecureStagingFile.TryCreateIn(link, "test");

            Assert.Null(path);
            Assert.Empty(Directory.GetFiles(target));
            var targetAclAfter = targetInfo.GetAccessControl()
                .GetSecurityDescriptorSddlForm(AccessControlSections.All);
            Assert.Equal(targetAclBefore, targetAclAfter);
        }
        finally
        {
            RemoveDirectoryLink(link);
            try
            {
                Directory.Delete(baseDir, recursive: true);
            }
            catch
            {
                // 清理失败不影响断言结果。
            }
        }
    }

    [Fact]
    public void TryCreateAt_RejectsReparsePointParent()
    {
        // 残留-2 补：父目录同检——root=link/Staging 时 parent 为 junction，必须拒。
        var baseDir = Path.Combine(Path.GetTempPath(), "sfs-test-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(baseDir, "target");
        var link = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(target);
        var targetInfo = new DirectoryInfo(target);
        var targetAclBefore = targetInfo.GetAccessControl()
            .GetSecurityDescriptorSddlForm(AccessControlSections.All);

        if (!TryCreateDirectoryLink(link, target))
        {
            // 造不出真 junction/symlink：降级只跑谓词单测，真 junction 行为面 notCovered。
            Directory.Delete(baseDir, recursive: true);
            return;
        }

        try
        {
            var path = SecureStagingFile.TryCreateAt(link + Path.DirectorySeparatorChar + "Staging", "test");

            Assert.Null(path);
            Assert.Empty(Directory.GetFiles(target, "*", SearchOption.AllDirectories));
            var targetAclAfter = targetInfo.GetAccessControl()
                .GetSecurityDescriptorSddlForm(AccessControlSections.All);
            Assert.Equal(targetAclBefore, targetAclAfter);
        }
        finally
        {
            RemoveDirectoryLink(link);
            try
            {
                Directory.Delete(baseDir, recursive: true);
            }
            catch
            {
                // 清理失败不影响断言结果。
            }
        }
    }

    [Fact]
    public void IsReparsePoint_NormalDirectory_ReturnsFalse()
    {
        var root = Path.Combine(Path.GetTempPath(), "sfs-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            Assert.False(SecureStagingFile.IsReparsePoint(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void IsReparsePoint_Junction_ReturnsTrue()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), "sfs-test-" + Guid.NewGuid().ToString("N"));
        var target = Path.Combine(baseDir, "target");
        var link = Path.Combine(baseDir, "link");
        Directory.CreateDirectory(target);

        if (!TryCreateDirectoryLink(link, target))
        {
            // 造不出真 junction/symlink：notCovered。
            Directory.Delete(baseDir, recursive: true);
            return;
        }

        try
        {
            Assert.True(SecureStagingFile.IsReparsePoint(link));
        }
        finally
        {
            RemoveDirectoryLink(link);
            try
            {
                Directory.Delete(baseDir, recursive: true);
            }
            catch
            {
                // 清理失败不影响断言结果。
            }
        }
    }

    [Fact]
    public void TryCreate_FullChain_HardensParentAndRoot()
    {
        // 残留-5：生产入口 TryCreate()（含 LenovoFanGuard 父目录收紧）零测试覆盖。
        // 真入口全链：父目录 ProgramData\LenovoFanGuard 收紧 + Staging 根收紧 + owner 夺回。
        // 副作用（与生产同态）：测试机会真实收紧 C:\ProgramData\LenovoFanGuard——文件删、
        // 目录保留不删。非 admin 首跑可能留下 owner=用户的收紧目录，下次 elevated 自愈。
        var path = SecureStagingFile.TryCreate("test");
        var isAdmin = new WindowsPrincipal(WindowsIdentity.GetCurrent())
            .IsInRole(WindowsBuiltInRole.Administrator);
        try
        {
            if (isAdmin)
            {
                Assert.NotNull(path);

                var parent = new DirectoryInfo(Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "LenovoFanGuard"));
                AssertHardened(parent.GetAccessControl());
                AssertOwnerReclaimed(parent.GetAccessControl());

                var staging = new DirectoryInfo(SecureStagingFile.StagingRoot);
                AssertHardened(staging.GetAccessControl());
                AssertOwnerReclaimed(staging.GetAccessControl());
            }
            else
            {
                // 非 admin：fail-safe null 不抛。
                Assert.Null(path);
            }
        }
        finally
        {
            if (path is not null) SecureStagingFile.TryDelete(path);
        }
    }

    /// <summary>造目录 symlink（需特权）或 junction（mklink /J 免特权）；都失败返回 false。</summary>
    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return Directory.Exists(link);
        }
        catch
        {
            // symlink 需 SeCreateSymbolicLinkPrivilege/开发者模式；回落 junction。
        }

        try
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return false;
            proc.WaitForExit(10_000);
            return proc.ExitCode == 0 && Directory.Exists(link);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>移除 junction/symlink 本体（不递归进 target）；best-effort。</summary>
    private static void RemoveDirectoryLink(string link)
    {
        try
        {
            // rmdir 对 junction/symlink 只摘链接，不碰 target 内容。
            var psi = new ProcessStartInfo("cmd.exe", $"/c rmdir \"{link}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5_000);
        }
        catch
        {
            // best-effort。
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

    private static void AssertOwnerReclaimed(FileSystemSecurity security)
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var owner = (SecurityIdentifier?)security.GetOwner(typeof(SecurityIdentifier));
        Assert.NotNull(owner);
        Assert.True(
            owner == system || owner == admins,
            $"owner 必须夺回为 SYSTEM 或 BUILTIN\\Administrators，实际：{owner}");
    }
}

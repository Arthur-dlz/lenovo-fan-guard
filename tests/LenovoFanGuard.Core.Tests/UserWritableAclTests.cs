using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using LenovoFanGuard.Core.Startup;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Startup;

/// <summary>
/// 自启注册可写判定谓词契约（t13 必修-2）：
/// 白名单必须包含当前用户自身 SID——Medium IL 同用户凭自身 SID 写 ACE 即可替换 exe/目录内容，
/// 缺 SID 是 fail-open（可写判不可写→放行注册）；World/Users/AuthenticatedUsers 写命中即拒；
/// 无关 SID 写权、仅 ReadAndExecute 均不得误判可写。目录（DirectorySecurity）与 exe 文件
/// （FileSecurity）同谓词。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UserWritableAclTests
{
    // 真实 elevated 产物 owner=Administrators，不在白名单：固定 owner 使用例与属主判定解耦。
    private static readonly SecurityIdentifier BuiltinAdministrators =
        new(WellKnownSidType.BuiltinAdministratorsSid, null);

    [Fact]
    public void IsUserWritable_CurrentUserSidWriteAce_ReturnsTrue()
    {
        // fail-open 回归锁：当前用户自身 SID 有写 ACE 必须判可写（拒注册），
        // 否则 Medium IL 同用户可写场景被放行。
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(
            userSid, FileSystemRights.WriteData, AccessControlType.Allow));

        Assert.True(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    [Theory]
    [InlineData(WellKnownSidType.WorldSid)]
    [InlineData(WellKnownSidType.BuiltinUsersSid)]
    [InlineData(WellKnownSidType.AuthenticatedUserSid)]
    public void IsUserWritable_WellKnownGroupWriteAce_ReturnsTrue(WellKnownSidType sidType)
    {
        var userSid = WindowsIdentity.GetCurrent().User;
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(sidType, null),
            FileSystemRights.Write,
            AccessControlType.Allow));

        Assert.True(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    [Fact]
    public void IsUserWritable_UnrelatedSidWriteAce_ReturnsFalse()
    {
        var userSid = WindowsIdentity.GetCurrent().User;
        var unrelated = new SecurityIdentifier("S-1-5-21-111111111-222222222-333333333-1001");
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(
            unrelated, FileSystemRights.Write, AccessControlType.Allow));

        Assert.False(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    [Fact]
    public void IsUserWritable_ReadOnlyAce_ReturnsFalse()
    {
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(
            userSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));

        Assert.False(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    [Fact]
    public void IsUserWritable_FileSecurityWithCurrentUserWriteAce_ReturnsTrue()
    {
        // exe 文件场景（FileSecurity）与目录同谓词：用户可写 exe 也必须判可写拒注册。
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(
            userSid, FileSystemRights.Write | FileSystemRights.AppendData, AccessControlType.Allow));

        Assert.True(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    [Theory]
    [InlineData(FileSystemRights.DeleteSubdirectoriesAndFiles)]
    [InlineData(FileSystemRights.ChangePermissions)]
    [InlineData(FileSystemRights.TakeOwnership)]
    public void IsUserWritable_AclManipulationRights_ReturnsTrue(FileSystemRights rights)
    {
        // t13 评审修-1：DELETE_CHILD 可顶换目录内容、WRITE_DAC 可自改 ACL 加回写 ACE、
        // TakeOwnership 可夺 owner——都属「可写」语义，命中必须判可写拒注册。
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(userSid, rights, AccessControlType.Allow));

        Assert.True(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    [Fact]
    public void IsUserWritable_TokenGroupInteractiveWriteAce_ReturnsTrue()
    {
        // t13 评审修-2：ACE 授 INTERACTIVE（同用户令牌组）时 Medium IL 同用户可写，
        // 白名单必须含全量令牌组（User+Groups），只比对 User 与三个 well-known SID 是 fail-open。
        var userSid = WindowsIdentity.GetCurrent().User;
        var interactive = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(interactive, FileSystemRights.Write, AccessControlType.Allow));

        Assert.True(UserWritableAcl.IsUserWritable(acl, userSid, new[] { interactive }));
    }

    [Fact]
    public void IsUserWritable_OwnerInTokenGroups_ReturnsTrue()
    {
        // t13 评审修-3：owner 隐含 READ_CONTROL|WRITE_DAC，可自改 ACL 加回写 ACE——
        // 用户/令牌组属主+DACL 收紧场景必须判可写拒注册。
        var interactive = new SecurityIdentifier(WellKnownSidType.InteractiveSid, null);
        var acl = new FileSecurity();
        acl.SetOwner(interactive);

        Assert.True(UserWritableAcl.IsUserWritable(acl, null, new[] { interactive }));
    }

    [Fact]
    public void IsUserWritable_UnrelatedOwnerAndReadOnlyAce_ReturnsFalse()
    {
        // 回归锁：owner/ACE 均不命中白名单（含令牌组）时不得误判可写。
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var unrelated = new SecurityIdentifier("S-1-5-21-111111111-222222222-333333333-1001");
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));

        Assert.False(UserWritableAcl.IsUserWritable(acl, userSid, new[] { unrelated }));
    }

    [Theory]
    [InlineData("S-1-5-32-544")]
    [InlineData("S-1-5-114")]
    public void IsUserWritable_ElevatedOnlySidFullControlAce_ReturnsFalse(string elevatedSidSddl)
    {
        // t13 评审修-5：elevated 令牌 Groups 必含启用组 BUILTIN\Administrators（S-1-5-32-544）
        // 与 S-1-5-114，但 UAC 过滤令牌里它们是 deny-only（Medium IL 不可作 Allow 匹配）。
        // Program Files 默认 ACL 授 Administrators FullControl——若不剔除，正常安装路径
        // 自启全被拒（fail-open 修成 fail-close）。锁「Administrators FullControl 不得误判可写」。
        var userSid = WindowsIdentity.GetCurrent().User;
        var elevatedSid = new SecurityIdentifier(elevatedSidSddl);
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(
            elevatedSid, FileSystemRights.FullControl, AccessControlType.Allow));

        Assert.False(UserWritableAcl.IsUserWritable(acl, userSid, new[] { elevatedSid }));
    }

    [Fact]
    public void IsUserWritable_OwnerElevatedOnlyAdministrators_ReturnsFalse()
    {
        // elevated 产物默认 owner=Administrators：属主若是仅 elevated 可用 SID，
        // 不得当作 Medium IL 可写证据（否则 Program Files 安装也拒）。
        var userSid = WindowsIdentity.GetCurrent().User;
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        acl.AddAccessRule(new FileSystemAccessRule(
            userSid, FileSystemRights.ReadAndExecute, AccessControlType.Allow));

        Assert.False(UserWritableAcl.IsUserWritable(
            acl, userSid, new[] { BuiltinAdministrators, new SecurityIdentifier("S-1-5-114") }));
    }

    // ===== 评审必修（t14 第二轮必修-4）：NULL DACL ≠ 空 DACL =====

    /// <summary>
    /// 用 SetNamedSecurityInfoW 把目录 DACL 设成真 NULL DACL（只写 DACL 段）：
    /// .NET 的 SetAccessControl/Persist 会连写 SACL 需 SeSecurityPrivilege，非本测试面。
    /// </summary>
    private static void SetNullDacl(string directory)
    {
        const int SeFileObject = 1; // SE_FILE_OBJECT（4 是 SE_REGISTRY_KEY，会报 ERROR_INVALID_PARAMETER）
        const int DaclSecurityInformation = 0x4;
        const int ProtectedDaclSecurityInformation = 0x20000000;

        var status = SetNamedSecurityInfoW(
            directory,
            SeFileObject,
            DaclSecurityInformation | ProtectedDaclSecurityInformation,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero,
            IntPtr.Zero);
        Assert.Equal(0, status); // ERROR_SUCCESS：设不上必须让用例失败，不得静默。
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int SetNamedSecurityInfoW(
        string pObjectName,
        int objectType,
        int securityInfo,
        IntPtr psidOwner,
        IntPtr psidGroup,
        IntPtr pDacl,
        IntPtr pSacl);

    [Fact]
    public void IsUserWritable_RealDirectoryWithNullDacl_ReturnsTrue_EveryoneFullControl()
    {
        // NULL DACL（无 DACL）= 全员完全控制。只扫 GetAccessRules 会因规则集为空误判不可写
        // ——攻击者可预置 null DACL 目录骗过提权自启核查（security fail-open），必须判可写。
        // 评审失败面即真实目录读取路径（FileSecurity 密封无法注入空规则集，用真目录实测）。
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var dir = Path.Combine(Path.GetTempPath(), "lfg-nullDacl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            SetNullDacl(dir);

            var acl = new DirectoryInfo(dir).GetAccessControl();
            Assert.True(UserWritableAcl.IsUserWritable(acl, userSid));
        }
        finally
        {
            // null DACL = 全员完全控制（含 DELETE），直接删；不留 null DACL 目录在 %TEMP%。
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void IsUserWritable_NullDaclRealDescriptor_ReturnsTrue()
    {
        // 描述符往返口径同锁：无 DACL 一律判可写。
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        var nullDacl = new RawSecurityDescriptor(ControlFlags.None, null, null, null, null);
        var nullDaclBytes = new byte[nullDacl.BinaryLength];
        nullDacl.GetBinaryForm(nullDaclBytes, 0);
        acl.SetSecurityDescriptorBinaryForm(nullDaclBytes);

        Assert.True(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    [Fact]
    public void IsUserWritable_EmptyDacl_RemainsNotWritable()
    {
        // 空 DACL（有 DACL 但 0 条 ACE）= 无人有权限，仍判不可写（不回归既有口径）。
        var userSid = WindowsIdentity.GetCurrent().User;
        var acl = new FileSecurity();
        acl.SetOwner(BuiltinAdministrators);
        var emptyDacl = new RawSecurityDescriptor(
            ControlFlags.DiscretionaryAclPresent, null, null, null, new RawAcl(2, 0));
        var emptyDaclBytes = new byte[emptyDacl.BinaryLength];
        emptyDacl.GetBinaryForm(emptyDaclBytes, 0);
        acl.SetSecurityDescriptorBinaryForm(emptyDaclBytes);

        Assert.False(UserWritableAcl.IsUserWritable(acl, userSid));
    }

    // ===== 评审必修（t14 第二轮必修-2）：祖先链可写判定（换目录重植 TOCTOU） =====

    [Fact]
    public void IsAncestryUserWritable_GrandparentWritable_ReturnsTrueAndStopsAtHit()
    {
        // 立即目录收紧但祖先留 DELETE/DELETE_CHILD 仍可换目录重植恶意 exe——祖先逐环核查，
        // 首个可写环命中即短路返回（不再访问更远祖先/卷根）。
        var root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        var start = Path.Combine(root, "a", "b", "c");
        var visited = new List<string>();
        var grandparent = Path.Combine(root, "a");

        var result = UserWritableAcl.IsAncestryUserWritable(start, dir =>
        {
            visited.Add(dir);
            return string.Equals(dir, grandparent, StringComparison.OrdinalIgnoreCase);
        });

        Assert.True(result);
        static string Trim(string p) => p.TrimEnd(Path.DirectorySeparatorChar);
        Assert.Equal(
            new[] { start, Path.Combine(root, "a", "b"), grandparent }.Select(Trim).ToArray(),
            visited.Select(Trim).ToArray());
    }

    [Fact]
    public void IsAncestryUserWritable_AllClean_ReturnsFalseVisitsUpToRoot()
    {
        var root = Path.GetPathRoot(Environment.CurrentDirectory)!;
        var start = Path.Combine(root, "a", "b");
        var visited = new List<string>();

        var result = UserWritableAcl.IsAncestryUserWritable(start, dir =>
        {
            visited.Add(dir);
            return false;
        });

        Assert.False(result);
        // 自身 → 祖先 → 卷根（含根）全覆盖。
        Assert.Equal(3, visited.Count);
        Assert.Equal(start, visited[0]);
        Assert.EndsWith("a", visited[1].TrimEnd(Path.DirectorySeparatorChar));
        Assert.Equal(
            root.TrimEnd(Path.DirectorySeparatorChar),
            visited[2].TrimEnd(Path.DirectorySeparatorChar));
    }

    [Fact]
    public void IsAncestryUserWritable_FetchThrows_ReturnsTrueFailClose()
    {
        // 取数异常按可写 fail-close（与调用方 IsDirectoryUserWritable 的 fail-safe 同口径）。
        var start = Path.Combine(Path.GetPathRoot(Environment.CurrentDirectory)!, "a", "b");

        var result = UserWritableAcl.IsAncestryUserWritable(start, _ => throw new InvalidOperationException("acl read failed"));

        Assert.True(result);
    }

    [Fact]
    public void IsAncestryUserWritable_EmptyPath_ReturnsTrueFailClose()
    {
        Assert.True(UserWritableAcl.IsAncestryUserWritable(string.Empty, _ => false));
    }
}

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
}

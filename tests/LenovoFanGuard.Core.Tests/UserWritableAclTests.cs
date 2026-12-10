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
    [Fact]
    public void IsUserWritable_CurrentUserSidWriteAce_ReturnsTrue()
    {
        // fail-open 回归锁：当前用户自身 SID 有写 ACE 必须判可写（拒注册），
        // 否则 Medium IL 同用户可写场景被放行。
        var userSid = WindowsIdentity.GetCurrent().User;
        Assert.NotNull(userSid);
        var acl = new FileSecurity();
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
        acl.AddAccessRule(new FileSystemAccessRule(
            userSid, FileSystemRights.Write | FileSystemRights.AppendData, AccessControlType.Allow));

        Assert.True(UserWritableAcl.IsUserWritable(acl, userSid));
    }
}

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LenovoFanGuard.Core.Startup;

/// <summary>
/// 自启注册可写判定谓词（t13 必修-2）：目录与 exe 文件共用。
/// 白名单=Everyone/Users/Authenticated Users + 当前用户自身 SID——Medium IL 同用户凭自身
/// SID 写 ACE 即可替换内容，缺 SID 是 fail-open。Allow 且具备写类权利（Write/WriteData/
/// AppendData/Delete）命中白名单才判可写。不读磁盘、不做异常兜底（fail-safe 由调用方负责）。
/// </summary>
[SupportedOSPlatform("windows")]
public static class UserWritableAcl
{
    /// <summary>
    /// <paramref name="acl"/> 是否存在白名单 SID 的写 ACE。白名单缺 <paramref name="userSid"/>
    /// 会让 Medium IL 同用户可写场景被放行（fail-open），调用方必须传
    /// <c>WindowsIdentity.GetCurrent().User</c>。
    /// </summary>
    public static bool IsUserWritable(FileSystemSecurity acl, SecurityIdentifier? userSid)
    {
        ArgumentNullException.ThrowIfNull(acl);

        var writableSids = new List<SecurityIdentifier>(4)
        {
            new(WellKnownSidType.WorldSid, null),
            new(WellKnownSidType.BuiltinUsersSid, null),
            new(WellKnownSidType.AuthenticatedUserSid, null),
        };
        if (userSid is not null)
        {
            writableSids.Add(userSid);
        }

        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if ((rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete)) == 0)
            {
                continue;
            }

            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (writableSids.Any(s => sid == s))
            {
                return true;
            }
        }

        return false;
    }
}

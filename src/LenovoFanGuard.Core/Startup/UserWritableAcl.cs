using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LenovoFanGuard.Core.Startup;

/// <summary>
/// 自启注册可写判定谓词（t13 必修-2）：目录与 exe 文件共用。
/// 白名单=Everyone/Users/Authenticated Users + 当前用户自身 SID + 全量令牌组（INTERACTIVE 等）。
/// 命中白名单即判可写的情形：Allow 且具备写类权利，或白名单 SID 是属主（owner 隐含
/// READ_CONTROL|WRITE_DAC，可自改 ACL 加回写 ACE）。不读磁盘、不做异常兜底
/// （fail-safe 由调用方负责）。
/// </summary>
[SupportedOSPlatform("windows")]
public static class UserWritableAcl
{
    /// <summary>
    /// 写类权利掩码：Write/WriteData/AppendData/Delete 之外，DeleteSubdirectoriesAndFiles
    /// （DELETE_CHILD 可顶换目录内容）、ChangePermissions（WRITE_DAC 可自改 ACL 加回写 ACE）、
    /// TakeOwnership（可夺 owner）都属「可写」语义，命中必须判可写（t13 评审修-1）。
    /// </summary>
    private const FileSystemRights WritableRights =
        FileSystemRights.Write
        | FileSystemRights.WriteData
        | FileSystemRights.AppendData
        | FileSystemRights.Delete
        | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.ChangePermissions
        | FileSystemRights.TakeOwnership;

    /// <summary>
    /// <paramref name="acl"/> 是否对白名单 SID 可写。白名单缺 <paramref name="userSid"/>/
    /// <paramref name="userGroups"/>（令牌组，INTERACTIVE 等）会让 Medium IL 同用户可写场景
    /// 被放行（fail-open），调用方必须传 <c>WindowsIdentity.GetCurrent()</c> 的 User+Groups。
    /// </summary>
    public static bool IsUserWritable(
        FileSystemSecurity acl,
        SecurityIdentifier? userSid,
        IEnumerable<SecurityIdentifier>? userGroups = null)
    {
        ArgumentNullException.ThrowIfNull(acl);

        var writableSids = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.WorldSid, null),
            new(WellKnownSidType.BuiltinUsersSid, null),
            new(WellKnownSidType.AuthenticatedUserSid, null),
        };
        if (userSid is not null)
        {
            writableSids.Add(userSid);
        }

        if (userGroups is not null)
        {
            writableSids.AddRange(userGroups);
        }

        // 属主隐含 READ_CONTROL|WRITE_DAC，可自改 ACL 加回写 ACE，等效可写（t13 评审修-3）。
        // owner 读取异常不在此吞——冒泡到调用方按可写 fail-safe 拒注册。
        if (acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
            && writableSids.Any(s => owner == s))
        {
            return true;
        }

        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            if ((rule.FileSystemRights & WritableRights) == 0)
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

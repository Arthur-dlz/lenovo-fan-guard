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
    /// 祖先链顶换能力专用掩码（t14 评审必修-1）：祖先目录对安装链的威胁只有「顶换目录链」——
    /// DELETE（删/改名自身）/DELETE_CHILD（顶换内容）/WRITE_DAC（自改 ACL）/TAKE_OWNERSHIP。
    /// 内容写类权利（Write/WriteData/AppendData）不构成顶换能力，计入会把卷根默认
    /// Authenticated Users:(AD) 误判可写 → Program Files 等任意 C:\ 安装的自启注册全灭。
    /// 属主命中仍判可写（owner 隐含 WRITE_DAC 即 ChangePermissions，在本掩码内）。
    /// </summary>
    public const FileSystemRights AncestrySwapRights =
        FileSystemRights.Delete
        | FileSystemRights.DeleteSubdirectoriesAndFiles
        | FileSystemRights.ChangePermissions
        | FileSystemRights.TakeOwnership;

    /// <summary>
    /// 仅 elevated 才在令牌中启用的 SID：UAC 过滤令牌里为 deny-only（Medium IL 不可作
    /// Allow ACE 匹配），elevated 后转启用组必入 <c>WindowsIdentity.Groups</c>。剔除防
    /// fail-close（t13 评审修-5）：不剔会把 Program Files 默认 ACL（Administrators
    /// FullControl）误判「用户可写」拒注册，正常安装路径自启全不可用。含
    /// BUILTIN\Administrators（S-1-5-32-544）与「本地帐户且属 Administrators」（S-1-5-114）。
    /// </summary>
    private static readonly SecurityIdentifier[] ElevatedOnlySids =
    {
        new(WellKnownSidType.BuiltinAdministratorsSid, null),
        new("S-1-5-114"),
    };

    /// <summary>
    /// <paramref name="acl"/> 是否对白名单 SID 可写。白名单缺 <paramref name="userSid"/>/
    /// <paramref name="userGroups"/>（令牌组，INTERACTIVE 等）会让 Medium IL 同用户可写场景
    /// 被放行（fail-open），调用方必须传 <c>WindowsIdentity.GetCurrent()</c> 的 User+Groups。
    /// <paramref name="userGroups"/> 中仅 elevated 可用的 SID（Administrators/S-1-5-114）
    /// 不算 Medium IL 可写证据，比对时剔除。
    /// <paramref name="writableRights"/> 缺省为全量写类权利；祖先链场景传
    /// <see cref="AncestrySwapRights"/>（只算顶换能力）。
    /// </summary>
    public static bool IsUserWritable(
        FileSystemSecurity acl,
        SecurityIdentifier? userSid,
        IEnumerable<SecurityIdentifier>? userGroups = null,
        FileSystemRights? writableRights = null)
    {
        ArgumentNullException.ThrowIfNull(acl);

        // t14 第二轮必修-4：NULL DACL（无 DACL）= 全员完全控制，必须判可写（拒注册）。
        // 以原始描述符判别，不依赖 GetAccessRules 的运行时合成规则（不同运行时可返回空
        // 规则集→误判不可写→提权自启 security fail-open）。空 DACL（DiscretionaryAclPresent
        // 且 0 条 ACE）不在此列：无人有权限，继续走属主/规则扫描（保持不可写口径）。
        var raw = new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0);
        if ((raw.ControlFlags & ControlFlags.DiscretionaryAclPresent) == 0
            || raw.DiscretionaryAcl is null)
        {
            return true;
        }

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
            writableSids.AddRange(
                userGroups.Where(g => !ElevatedOnlySids.Any(e => e == g)));
        }

        // 属主隐含 READ_CONTROL|WRITE_DAC，可自改 ACL 加回写 ACE，等效可写（t13 评审修-3）。
        // owner 读取异常不在此吞——冒泡到调用方按可写 fail-safe 拒注册。
        if (acl.GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
            && writableSids.Any(s => owner == s))
        {
            return true;
        }

        var rightsMask = writableRights ?? WritableRights;

        foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow)
            {
                continue;
            }

            // t14 第三轮必修-1：InheritOnly（(IO)）ACE 只向下继承、对本对象零效力，计入会把
            // 卷根默认 ACL 的 (OI)(CI)(IO)(M) 误判可写（连带任意 C:\ 安装自启全灭）。
            if ((rule.PropagationFlags & PropagationFlags.InheritOnly) != 0)
            {
                continue;
            }

            if ((rule.FileSystemRights & rightsMask) == 0)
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

    /// <summary>
    /// 目录至卷根祖先链可写判定（t14 第二轮必修-2）：exe 立即目录收紧但祖先目录留
    /// DELETE/DELETE_CHILD 仍可换目录重植恶意 exe 后由 HighestAvailable 拉起（提权 TOCTOU）。
    /// 自身→祖先逐环由 <paramref name="isDirectoryUserWritable"/> 判定，任一环可写即 true；
    /// 空路径/路径不可解析/取数抛按可写 fail-close（与调用方 fail-safe 同口径）。
    /// t14 第三轮必修-1：卷根跳过不判定——卷根默认 ACL（Authenticated Users:(AD)、
    /// (OI)(CI)(IO)(M)）是机器常态且内容写不构成对安装树的顶换能力，计入会把 Program Files
    /// 等任意 C:\ 安装误判可写全灭。
    /// </summary>
    public static bool IsAncestryUserWritable(
        string directory,
        Func<string, bool> isDirectoryUserWritable)
    {
        ArgumentNullException.ThrowIfNull(isDirectoryUserWritable);

        if (string.IsNullOrWhiteSpace(directory))
        {
            return true;
        }

        DirectoryInfo? current;
        try
        {
            current = new DirectoryInfo(Path.GetFullPath(directory));
        }
        catch
        {
            return true; // 路径不可解析 fail-close。
        }

        while (current is not null)
        {
            // 卷根（Parent == null）跳过：见方法注释。
            if (current.Parent is not null)
            {
                try
                {
                    if (isDirectoryUserWritable(current.FullName))
                    {
                        return true;
                    }
                }
                catch
                {
                    return true; // 取数失败 fail-close。
                }
            }

            current = current.Parent;
        }

        return false;
    }
}

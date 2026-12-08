using System.Security;

namespace LenovoFanGuard.Core.Startup;

/// <summary>
/// Windows 计划任务 XML 模板（纯字符串构建，便于解析测试）：
/// 登录触发 + InteractiveToken + HighestAvailable，配合 app.manifest 的
/// requireAdministrator 实现登录后以管理员身份静默自启、不弹 UAC；
/// 忽略重复实例、电池限制与执行时限，动作仅 Command（不带参数）。
/// 可执行路径与用户名经 <see cref="SecurityElement.Escape(string)"/> 转义。
/// </summary>
public static class StartupTaskXml
{
    /// <summary>
    /// 生成 schtasks <c>/Create /XML</c> 使用的任务定义（encoding="UTF-16"，
    /// 落盘时需以 <see cref="System.Text.Encoding.Unicode"/> 写入）。
    /// </summary>
    /// <param name="executablePath">要自启的可执行文件绝对路径。</param>
    /// <param name="userId">登录触发器与主体使用的用户（通常为 <c>DOMAIN\user</c>）。</param>
    public static string Build(string executablePath, string userId)
    {
        var user = SecurityElement.Escape(userId) ?? string.Empty;
        var command = SecurityElement.Escape(executablePath) ?? string.Empty;

        return $"""
<?xml version="1.0" encoding="UTF-16"?>
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Triggers>
    <LogonTrigger>
      <Enabled>true</Enabled>
      <UserId>{user}</UserId>
    </LogonTrigger>
  </Triggers>
  <Principals>
    <Principal id="Author">
      <UserId>{user}</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>HighestAvailable</RunLevel>
    </Principal>
  </Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <StartWhenAvailable>true</StartWhenAvailable>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Enabled>true</Enabled>
  </Settings>
  <Actions Context="Author">
    <Exec>
      <Command>{command}</Command>
    </Exec>
  </Actions>
</Task>
""";
    }
}

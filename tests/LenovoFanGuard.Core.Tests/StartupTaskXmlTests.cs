using System.Xml.Linq;
using LenovoFanGuard.Core.Startup;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Startup;

/// <summary>
/// 计划任务 XML 模板契约（从 StartupTaskHelper 私有 BuildTaskXml 下沉）：
/// UTF-16 声明、任务版本 1.2、登录触发器带用户、InteractiveToken + HighestAvailable、
/// 忽略重复实例/电池/无限执行时间、动作仅 Command 无 Arguments、特殊字符转义后可解析。
/// 只锁任务定义，不替代真实 schtasks 注册（实机项 notCovered）。
/// </summary>
public sealed class StartupTaskXmlTests
{
    private static readonly XNamespace TaskNamespace =
        "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private const string Executable = @"C:\Program Files\LenovoFanGuard\LenovoFanGuard.App.exe";
    private const string User = @"DESKTOP-ABC\Arthur";

    [Fact]
    public void Build_DeclaresUtf16AndTaskVersion12()
    {
        var document = XDocument.Parse(StartupTaskXml.Build(Executable, User));

        Assert.Equal("1.0", document.Declaration?.Version);
        Assert.Equal("UTF-16", document.Declaration?.Encoding);
        var root = document.Root;
        Assert.NotNull(root);
        Assert.Equal(TaskNamespace + "Task", root!.Name);
        Assert.Equal("1.2", root.Attribute("version")?.Value);
    }

    [Fact]
    public void Build_LogonTrigger_IsEnabledAndUsesSuppliedUser()
    {
        var document = XDocument.Parse(StartupTaskXml.Build(Executable, User));

        var trigger = document.Root!.Element(TaskNamespace + "Triggers")!
            .Element(TaskNamespace + "LogonTrigger");
        Assert.NotNull(trigger);
        Assert.Equal("true", trigger!.Element(TaskNamespace + "Enabled")?.Value);
        var triggerUser = trigger.Element(TaskNamespace + "UserId")?.Value;
        var principalUser = document.Root
            .Element(TaskNamespace + "Principals")!
            .Element(TaskNamespace + "Principal")!
            .Element(TaskNamespace + "UserId")?.Value;
        Assert.Equal(User, triggerUser);
        Assert.Equal(User, principalUser);
    }

    [Fact]
    public void Build_Principal_RunsInteractiveWithHighestAvailable()
    {
        var document = XDocument.Parse(StartupTaskXml.Build(Executable, User));

        var principal = document.Root!
            .Element(TaskNamespace + "Principals")!
            .Element(TaskNamespace + "Principal");
        Assert.NotNull(principal);
        Assert.Equal("InteractiveToken", principal!.Element(TaskNamespace + "LogonType")?.Value);
        Assert.Equal("HighestAvailable", principal.Element(TaskNamespace + "RunLevel")?.Value);
    }

    [Fact]
    public void Build_Settings_IgnoreNewAndBatteryAndUnlimitedRuntime()
    {
        var document = XDocument.Parse(StartupTaskXml.Build(Executable, User));

        var settings = document.Root!.Element(TaskNamespace + "Settings");
        Assert.NotNull(settings);
        Assert.Equal("IgnoreNew", settings!.Element(TaskNamespace + "MultipleInstancesPolicy")?.Value);
        Assert.Equal("false", settings.Element(TaskNamespace + "DisallowStartIfOnBatteries")?.Value);
        Assert.Equal("false", settings.Element(TaskNamespace + "StopIfGoingOnBatteries")?.Value);
        Assert.Equal("true", settings.Element(TaskNamespace + "StartWhenAvailable")?.Value);
        Assert.Equal("PT0S", settings.Element(TaskNamespace + "ExecutionTimeLimit")?.Value);
    }

    [Fact]
    public void Build_Action_HasEscapedCommandAndNoArguments()
    {
        var document = XDocument.Parse(StartupTaskXml.Build(Executable, User));

        var exec = document.Root!
            .Element(TaskNamespace + "Actions")!
            .Element(TaskNamespace + "Exec");
        Assert.NotNull(exec);
        Assert.Equal(Executable, exec!.Element(TaskNamespace + "Command")?.Value);
        Assert.Null(exec.Element(TaskNamespace + "Arguments"));
    }

    [Fact]
    public void Build_SpecialCharactersInPathAndUser_RoundTripAfterParsing()
    {
        const string trickyExecutable = @"C:\Tools & Co\<Fan> ""guard"".exe";
        const string trickyUser = @"DOMAIN\user & <ops>";

        var document = XDocument.Parse(StartupTaskXml.Build(trickyExecutable, trickyUser));

        var exec = document.Root!
            .Element(TaskNamespace + "Actions")!
            .Element(TaskNamespace + "Exec");
        Assert.Equal(trickyExecutable, exec!.Element(TaskNamespace + "Command")?.Value);
        var triggerUser = document.Root
            .Element(TaskNamespace + "Triggers")!
            .Element(TaskNamespace + "LogonTrigger")!
            .Element(TaskNamespace + "UserId")?.Value;
        Assert.Equal(trickyUser, triggerUser);
    }
}

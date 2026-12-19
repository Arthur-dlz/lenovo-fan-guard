using LenovoFanGuard.Cli;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// CLI 用法与退出码契约：只覆盖 <see cref="CliCommands.Run"/> 中 Execute 之前的纯解析路径，
/// 以及 <see cref="CliCommands.RunEmergencyRestore"/> 的静态急停钩子释放契约。
/// <para>
/// 安全边界（硬约束，新增用例前必读）：本类禁止出现 levels 的任何合法参数（含无参默认 2s）、
/// 也禁止 telemetry/max/dytc/dytc-set/flip/sleepguard 等任何会进入 Execute 的合法组合——
/// 这些路径会真开 <c>\\.\EnergyDrv</c>、写强冷/DYTC 档位或在测试机上真跑续保循环。
/// 只允许：空参数/帮助、未知命令、非 -- 开头的畸形参数、非数字值、以及各命令的越界数值。
/// RunEmergencyRestore/IsWriteCommandInFlight 的急停钩子用例只碰静态急停钩子，不打开设备、不写档。
/// </para>
/// </summary>
public sealed class CliCommandsTests
{
    [Fact]
    public void Run_NoArguments_ReturnsSuccess()
    {
        Assert.Equal(0, CliCommands.Run(Array.Empty<string>()));
    }

    [Theory]
    [InlineData("-h")]
    [InlineData("--help")]
    [InlineData("help")]
    public void Run_HelpVariants_ReturnSuccess(string arg)
    {
        Assert.Equal(0, CliCommands.Run(new[] { arg }));
    }

    [Theory]
    [InlineData("bogus")]
    public void Run_UnknownCommand_ReturnsUsageExitCode(string command)
    {
        Assert.Equal(2, CliCommands.Run(new[] { command }));
    }

    [Theory]
    [InlineData("telemetry", "oops")]
    [InlineData("telemetry", "--samples", "abc")]
    public void Run_MalformedArguments_ReturnUsageExitCode(params string[] args)
    {
        Assert.Equal(2, CliCommands.Run(args));
    }

    [Theory]
    [InlineData("telemetry", "--samples", "0")]
    [InlineData("telemetry", "--samples", "61")]
    [InlineData("levels", "--hold-seconds", "0")]
    [InlineData("levels", "--hold-seconds", "61")]
    [InlineData("max", "--seconds", "301")]
    [InlineData("dytc", "--seconds", "301")]
    [InlineData("sleepguard", "--minutes", "31")]
    public void Run_OutOfRangeOptionValues_ReturnUsageExitCode(params string[] args)
    {
        // 越界检查先于 Execute：这些调用不会打开设备或写风扇。
        Assert.Equal(2, CliCommands.Run(args));
    }

    [Fact]
    public void RunEmergencyRestore_WhenRegistered_RunsOnceAndClears()
    {
        CliCommands.ClearEmergencyRestore();
        try
        {
            var calls = 0;
            CliCommands.SetEmergencyRestore(() => calls++);

            // Ctrl+C 与 ProcessExit 可能连续触发：Interlocked.Exchange 保证只执行一次。
            CliCommands.RunEmergencyRestore();
            CliCommands.RunEmergencyRestore();

            Assert.Equal(1, calls);
        }
        finally
        {
            CliCommands.ClearEmergencyRestore();
        }
    }

    [Fact]
    public void RunEmergencyRestore_WhenActionThrows_SwallowsExceptionAndClears()
    {
        CliCommands.ClearEmergencyRestore();
        try
        {
            var callCount = 0;
            CliCommands.SetEmergencyRestore(() =>
            {
                Interlocked.Increment(ref callCount);
                throw new InvalidOperationException("simulated emergency failure");
            });

            // 先取走再执行：异常被吞掉（现场中断不追加异常），钩子已清空，再次调用同样安全。
            Assert.Null(Record.Exception(CliCommands.RunEmergencyRestore));
            Assert.Null(Record.Exception(CliCommands.RunEmergencyRestore));

            // 一次性急停钩子契约：只跑一次，第二次不得重入（永不重置也能过）。
            Assert.Equal(1, callCount);
        }
        finally
        {
            CliCommands.ClearEmergencyRestore();
        }
    }

    [Fact]
    public void RunEmergencyRestore_WhenNoneRegistered_IsNoOp()
    {
        CliCommands.ClearEmergencyRestore();
        try
        {
            Assert.Null(Record.Exception(CliCommands.RunEmergencyRestore));
        }
        finally
        {
            CliCommands.ClearEmergencyRestore();
        }
    }

    [Fact]
    public void IsWriteCommandInFlight_WhenNoHookRegistered_ReturnsFalse()
    {
        CliCommands.ClearEmergencyRestore();
        try
        {
            Assert.False(CliCommands.IsWriteCommandInFlight);
        }
        finally
        {
            CliCommands.ClearEmergencyRestore();
        }
    }

    [Fact]
    public void IsWriteCommandInFlight_WhenHookRegistered_ReturnsTrue()
    {
        CliCommands.ClearEmergencyRestore();
        try
        {
            CliCommands.SetEmergencyRestore(() => { });

            Assert.True(CliCommands.IsWriteCommandInFlight);
        }
        finally
        {
            CliCommands.ClearEmergencyRestore();
        }
    }

    [Fact]
    public void IsWriteCommandInFlight_AfterRunEmergencyRestoreWithoutClear_ReturnsTrue()
    {
        // 急停触发后钩子已消费但中断语境仍在：写档在途须继续视为在飞，
        // 否则 Ctrl+C 在收尾前二次到来会被当只读放行终止进程。
        CliCommands.ClearEmergencyRestore();
        try
        {
            CliCommands.SetEmergencyRestore(() => { });
            CliCommands.RunEmergencyRestore();

            Assert.True(CliCommands.IsWriteCommandInFlight);
        }
        finally
        {
            CliCommands.ClearEmergencyRestore();
        }
    }

    [Fact]
    public void IsWriteCommandInFlight_AfterClear_ReturnsFalse()
    {
        CliCommands.ClearEmergencyRestore();
        try
        {
            CliCommands.SetEmergencyRestore(() => { });
            CliCommands.RunEmergencyRestore();

            CliCommands.ClearEmergencyRestore();

            Assert.False(CliCommands.IsWriteCommandInFlight);
        }
        finally
        {
            CliCommands.ClearEmergencyRestore();
        }
    }

    [Fact]
    public void FormatTelemetryDiagnosticLine_WhenOk_ReturnsNull()
    {
        Assert.Null(CliCommands.FormatTelemetryDiagnosticLine(ProbeDiagnosticState.Ok, lastError: null));
    }

    [Fact]
    public void FormatTelemetryDiagnosticLine_WhenFailing_IncludesStateGuidanceAndLastError()
    {
        var line = CliCommands.FormatTelemetryDiagnosticLine(
            ProbeDiagnosticState.InsufficientPrivileges,
            lastError: "UnauthorizedAccessException: denied");

        Assert.NotNull(line);
        Assert.Contains("diagnostic=InsufficientPrivileges", line);
        Assert.Contains("管理员权限", line);
        Assert.Contains("lastError=UnauthorizedAccessException: denied", line);
    }

    [Fact]
    public void FormatTelemetryDiagnosticLine_WhenMissingPawnIoWithoutError_IncludesInstallHint()
    {
        var line = CliCommands.FormatTelemetryDiagnosticLine(
            ProbeDiagnosticState.PawnIoMissing,
            lastError: null);

        Assert.NotNull(line);
        Assert.Contains("diagnostic=PawnIoMissing", line);
        Assert.Contains("winget install namazso.PawnIO", line);
        Assert.DoesNotContain("lastError=", line);
    }

    [Fact]
    public void FormatTelemetryDiagnosticLine_WhenOpenFailed_IncludesSingleLineErrorOnce()
    {
        var line = CliCommands.FormatTelemetryDiagnosticLine(
            ProbeDiagnosticState.OpenFailed,
            lastError: "Win32Exception: open boom\r\ndetail line");

        Assert.NotNull(line);
        Assert.Contains("diagnostic=OpenFailed", line);
        Assert.DoesNotContain("\r", line);
        Assert.DoesNotContain("\n", line);
        Assert.Contains("lastError=Win32Exception: open boom detail line", line);
        Assert.Equal(1, line.Split("open boom", StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void FormatTelemetryDiagnosticLine_WhenNoTemperatureSensors_IncludesGuidance()
    {
        var line = CliCommands.FormatTelemetryDiagnosticLine(
            ProbeDiagnosticState.NoTemperatureSensors,
            lastError: null);

        Assert.NotNull(line);
        Assert.Contains("diagnostic=NoTemperatureSensors", line);
        Assert.Contains("温度传感器", line);
        Assert.DoesNotContain("lastError=", line);
    }
}

using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// 传感器状态/数据来源文案契约（C-1/A-5）：温度全 n/a/不可用但占用率可用禁止显示『正常』、
/// HwInfo 兜底/占用兜底文案可区分来源、snapshot null 不得显示『正常』、
/// LHM 连续失败两分支既有文案一字不回归、探针留痕尾注可查。
/// </summary>
public sealed class TelemetryStatusTextTests
{
    private static TelemetrySnapshot Snapshot(
        double? package = null,
        double? coreMax = null,
        double? usage = null,
        TelemetrySource source = TelemetrySource.LibreHardwareMonitor)
        => new(package, coreMax, null, usage, false, source);

    [Fact]
    public void SensorStatus_TemperatureUnavailableButUsageAvailable_NeverSaysNormal()
    {
        // 温度全 n/a/不可用但占用率可用 → 『温度不可用（已降级占用率兜底）』，禁止『正常』。
        var text = TelemetryStatusText.SensorStatus(
            telemetryFailing: false,
            telemetryFallenBack: false,
            Snapshot(usage: 42.5, source: TelemetrySource.SystemTimesFallback));

        Assert.Equal("温度不可用（已降级占用率兜底）", text);
        Assert.DoesNotContain("正常", text);
    }

    [Fact]
    public void SensorStatus_HwInfoWithTemperature_SaysHwInfoFallback()
    {
        var text = TelemetryStatusText.SensorStatus(
            telemetryFailing: false,
            telemetryFallenBack: false,
            Snapshot(package: 55.0, source: TelemetrySource.HwInfo));

        Assert.Equal("温度来自 HWiNFO 兜底", text);
    }

    [Fact]
    public void SensorStatus_LhmWithTemperature_SaysNormal()
    {
        Assert.Equal("正常", TelemetryStatusText.SensorStatus(
            telemetryFailing: false,
            telemetryFallenBack: false,
            Snapshot(package: 55.0)));
    }

    [Fact]
    public void SensorStatus_NullSnapshot_DoesNotSayNormal()
    {
        var text = TelemetryStatusText.SensorStatus(
            telemetryFailing: false,
            telemetryFallenBack: false,
            snapshot: null);

        Assert.NotEqual("正常", text);
        Assert.NotEmpty(text);
    }

    [Fact]
    public void SensorStatus_AllUnavailable_DoesNotSayNormal()
    {
        // 有快照但温度/占用全不可用（如仅功耗）：不得显示『正常』。
        var text = TelemetryStatusText.SensorStatus(
            telemetryFailing: false,
            telemetryFallenBack: false,
            Snapshot(package: null, usage: null));

        Assert.NotEqual("正常", text);
        Assert.NotEmpty(text);
    }

    [Fact]
    public void SensorStatus_OnlyNonFiniteTemperature_KeepsExistingAnomalyText()
    {
        var snapshot = new TelemetrySnapshot(
            double.NaN, null, null, 42.5, false, TelemetrySource.LibreHardwareMonitor);

        Assert.Equal(
            "读数异常（非有限值，按温度不可用处理）",
            TelemetryStatusText.SensorStatus(false, false, snapshot));
    }

    [Fact]
    public void SensorStatus_LhmConsecutiveFailureBranches_KeepExistingTextVerbatim()
    {
        // 既有 LHM 连续失败两分支文案一字不改（不回归红线）。
        Assert.Equal(
            "连续失败（已回落 DYTC 性能档）",
            TelemetryStatusText.SensorStatus(true, telemetryFallenBack: true, Snapshot(package: 55.0)));
        Assert.Equal(
            "连续失败（当前模式未切换档位）",
            TelemetryStatusText.SensorStatus(true, telemetryFallenBack: false, Snapshot(package: 55.0)));
    }

    [Fact]
    public void SensorStatus_AppendsProbeErrorTailNote_WhenPresent()
    {
        // D-1 探针留痕并入文案尾注；空/无留痕不加尾注。
        var withError = TelemetryStatusText.SensorStatus(
            false, false, Snapshot(package: 55.0), probeError: "InvalidOperationException: boom");
        Assert.StartsWith("正常", withError);
        Assert.Contains("探针留痕", withError);
        Assert.Contains("boom", withError);

        var withoutError = TelemetryStatusText.SensorStatus(
            false, false, Snapshot(package: 55.0), probeError: null);
        Assert.Equal("正常", withoutError);
    }

    [Fact]
    public void SourceDisplay_ShowsHwInfoAndFallbackSourcesHonestly()
    {
        // A-5：UI『数据来源』行如实显示新源；SystemTimesFallback 显示含『兜底』。
        Assert.Equal("HwInfo（共享内存）", TelemetryStatusText.SourceDisplay(TelemetrySource.HwInfo));
        Assert.Contains("兜底", TelemetryStatusText.SourceDisplay(TelemetrySource.SystemTimesFallback));
        Assert.Equal("LibreHardwareMonitor", TelemetryStatusText.SourceDisplay(TelemetrySource.LibreHardwareMonitor));
    }

    [Fact]
    public void FormatProbeGuidance_ReturnsActionableChineseGuidanceForEachState()
    {
        Assert.Equal(string.Empty, TelemetryStatusText.FormatProbeGuidance(ProbeDiagnosticState.Ok));

        var pawnIoMissing = TelemetryStatusText.FormatProbeGuidance(ProbeDiagnosticState.PawnIoMissing);
        Assert.Contains("PawnIO", pawnIoMissing);
        Assert.Contains("winget install namazso.PawnIO", pawnIoMissing);
        Assert.Contains("HWiNFO", pawnIoMissing);

        var notElevated = TelemetryStatusText.FormatProbeGuidance(ProbeDiagnosticState.InsufficientPrivileges);
        Assert.Contains("管理员权限", notElevated);

        var noTemp = TelemetryStatusText.FormatProbeGuidance(ProbeDiagnosticState.NoTemperatureSensors);
        Assert.Contains("温度传感器", noTemp);
        Assert.Contains("PawnIO", noTemp);

        var openFailedWithErr = TelemetryStatusText.FormatProbeGuidance(
            ProbeDiagnosticState.OpenFailed, "Win32Exception: access denied");
        Assert.Contains("初始化失败", openFailedWithErr);
        Assert.Contains("access denied", openFailedWithErr);

        var openFailedNoErr = TelemetryStatusText.FormatProbeGuidance(ProbeDiagnosticState.OpenFailed, null);
        Assert.Contains("初始化失败", openFailedNoErr);
    }

    [Fact]
    public void PawnIoConstants_MatchOfficialUrlAndWingetCommand()
    {
        Assert.Equal("https://pawnio.eu/", TelemetryStatusText.PawnIoOfficialUrl);
        Assert.Equal("winget install namazso.PawnIO", TelemetryStatusText.PawnIoWingetCommand);
    }

    [Theory]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, false, null, null, TelemetrySource.SystemTimesFallback, true)]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, false, double.NaN, null, TelemetrySource.LibreHardwareMonitor, true)]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, false, double.NaN, 70.0, TelemetrySource.HwInfo, false)]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, false, double.PositiveInfinity, null, TelemetrySource.LibreHardwareMonitor, true)]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, false, 62.5, null, TelemetrySource.HwInfo, false)]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, false, null, 70.0, TelemetrySource.HwInfo, false)]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, false, 58.0, null, TelemetrySource.LibreHardwareMonitor, false)]
    [InlineData(ProbeDiagnosticState.PawnIoMissing, true, null, null, TelemetrySource.SystemTimesFallback, false)]
    [InlineData(ProbeDiagnosticState.Ok, false, null, null, TelemetrySource.SystemTimesFallback, false)]
    [InlineData(ProbeDiagnosticState.InsufficientPrivileges, false, null, null, TelemetrySource.SystemTimesFallback, false)]
    [InlineData(ProbeDiagnosticState.NoTemperatureSensors, false, null, null, TelemetrySource.SystemTimesFallback, false)]
    [InlineData(ProbeDiagnosticState.OpenFailed, false, null, null, TelemetrySource.SystemTimesFallback, false)]
    public void ShouldPromptPawnIoMissing_EvaluatesStateSuppressionAndTemperature(
        ProbeDiagnosticState state,
        bool suppressed,
        double? packageTemp,
        double? coreMaxTemp,
        TelemetrySource source,
        bool expected)
    {
        var snapshot = Snapshot(package: packageTemp, coreMax: coreMaxTemp, usage: 30.0, source: source);
        Assert.Equal(expected, TelemetryStatusText.ShouldPromptPawnIoMissing(state, snapshot, suppressed));
    }

    [Fact]
    public void ShouldPromptPawnIoMissing_NullSnapshot_PromptsOnlyWhenMissingAndNotSuppressed()
    {
        Assert.True(TelemetryStatusText.ShouldPromptPawnIoMissing(
            ProbeDiagnosticState.PawnIoMissing, snapshot: null, suppressed: false));
        Assert.False(TelemetryStatusText.ShouldPromptPawnIoMissing(
            ProbeDiagnosticState.PawnIoMissing, snapshot: null, suppressed: true));
        Assert.False(TelemetryStatusText.ShouldPromptPawnIoMissing(
            ProbeDiagnosticState.Ok, snapshot: null, suppressed: false));
        Assert.False(TelemetryStatusText.ShouldPromptPawnIoMissing(
            ProbeDiagnosticState.InsufficientPrivileges, snapshot: null, suppressed: false));
    }
}

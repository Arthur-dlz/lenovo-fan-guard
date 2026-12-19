namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// 仪表盘传感器状态/数据来源文案（纯静态，可测）：温度不可用但占用率兜底可用时禁止显示『正常』，
/// 如实区分 LHM 正常/HWiNFO 兜底/占用率兜底来源；LHM 连续失败两分支沿用既有文案一字不改。
/// </summary>
public static class TelemetryStatusText
{
    /// <summary>PawnIO 官方下载页地址（仅允许 HTTPS pawnio.eu）。</summary>
    public const string PawnIoOfficialUrl = "https://pawnio.eu/";

    /// <summary>PawnIO 官方 winget 安装命令。</summary>
    public const string PawnIoWingetCommand = "winget install namazso.PawnIO";

    /// <summary>
    /// 是否应弹出 PawnIO 缺失引导提示（纯静态，可测）：仅当诊断状态为
    /// <see cref="ProbeDiagnosticState.PawnIoMissing"/>、未勾选「下次不再提示」
    /// 且当前无有效温度读数（含 HWiNFO 兜底）时返回 true。
    /// </summary>
    public static bool ShouldPromptPawnIoMissing(
        ProbeDiagnosticState state,
        TelemetrySnapshot? snapshot,
        bool suppressed)
        => state == ProbeDiagnosticState.PawnIoMissing
           && !suppressed
           && snapshot?.EffectiveTemperatureCelsius is null;

    /// <summary>数据来源显示名（A-5：如实显示 HwInfo 新源；兜底源文案含『兜底』）。</summary>
    public static string SourceDisplay(TelemetrySource source) => source switch
    {
        TelemetrySource.HwInfo => "HwInfo（共享内存）",
        TelemetrySource.SystemTimesFallback => "SystemTimes 兜底（占用率）",
        _ => source.ToString(),
    };

    /// <summary>
    /// 传感器状态行。<paramref name="probeError"/> 非空时以尾注形式附探针留痕（D-1 可查证）。
    /// </summary>
    public static string SensorStatus(
        bool telemetryFailing,
        bool telemetryFallenBack,
        TelemetrySnapshot? snapshot,
        string? probeError = null)
    {
        var text = SensorStatusCore(telemetryFailing, telemetryFallenBack, snapshot);
        return string.IsNullOrEmpty(probeError)
            ? text
            : $"{text}（探针留痕：{Truncate(probeError, 120)}）";
    }

    private static string SensorStatusCore(
        bool telemetryFailing,
        bool telemetryFallenBack,
        TelemetrySnapshot? snapshot)
    {
        // LHM 连续失败两分支既有文案一字不改（不回归红线）。
        if (telemetryFailing)
        {
            return telemetryFallenBack
                ? "连续失败（已回落 DYTC 性能档）"
                : "连续失败（当前模式未切换档位）";
        }

        if (snapshot is null)
        {
            return "尚无可用快照（采样基线中）";
        }

        if (HasOnlyNonFiniteTemperature(snapshot))
        {
            return "读数异常（非有限值，按温度不可用处理）";
        }

        if (snapshot.EffectiveTemperatureCelsius is not null)
        {
            return snapshot.Source == TelemetrySource.HwInfo
                ? "温度来自 HWiNFO 兜底"
                : "正常";
        }

        // 温度全 n/a/不可用：占用率可用 → 如实标注已降级占用率兜底，禁止『正常』。
        return snapshot.CpuUsagePercent is { } usage && double.IsFinite(usage)
            ? "温度不可用（已降级占用率兜底）"
            : "温度/占用不可用（无可用读数）";
    }

    /// <summary>
    /// 存在温度读数但全部被非有限值（NaN/±∞）过滤掉：展示层据此标注「读数异常」。
    /// 与 <see cref="TelemetrySnapshot.EffectiveTemperatureCelsius"/> 同源：
    /// 单边有效时策略仍可用，只有全无效才算温度不可用。
    /// </summary>
    public static bool HasOnlyNonFiniteTemperature(TelemetrySnapshot? snapshot)
        => snapshot is not null
           && (snapshot.CpuPackageTemperatureCelsius is not null
               || snapshot.MaxCoreTemperatureCelsius is not null)
           && snapshot.EffectiveTemperatureCelsius is null;

    /// <summary>
    /// 探针诊断指引文案（纯静态，不碰 PawnIo/权限 API）：供仪表盘提示行与 CLI 诊断输出使用。
    /// </summary>
    public static string FormatProbeGuidance(ProbeDiagnosticState state, string? probeError = null)
        => state switch
        {
            ProbeDiagnosticState.Ok => string.Empty,
            ProbeDiagnosticState.PawnIoMissing =>
                $"未检测到 PawnIO 驱动，请运行 {PawnIoWingetCommand} 或启用 HWiNFO64 共享内存。",
            ProbeDiagnosticState.InsufficientPrivileges =>
                "当前无管理员权限，无法读取 CPU 温度传感器；请以管理员身份运行。",
            ProbeDiagnosticState.NoTemperatureSensors =>
                "已连接但未读到有效 CPU 温度传感器，请确认 PawnIO 驱动或 HWiNFO64 共享内存状态。",
            ProbeDiagnosticState.OpenFailed => string.IsNullOrWhiteSpace(probeError)
                ? "硬件探针初始化失败，请确认 PawnIO 驱动或以管理员身份运行。"
                : $"硬件探针初始化失败：{Truncate(probeError, 120)}",
            _ => string.Empty,
        };

    private static string Truncate(string text, int maxLength)
        => text.Length <= maxLength ? text : text[..maxLength] + "…";
}

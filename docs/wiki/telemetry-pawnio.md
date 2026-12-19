# Telemetry & PawnIO Findings

Back to [index.md](index.md) · Related: [decisions.md](decisions.md).

## Findings Recorded on 2026-12-19 (`lenovo-fan-guard@8f8f122`)

1. **`LibreHardwareMonitorLib` 0.9.6 PawnIO API Surface:**
   - As of `lenovo-fan-guard@8f8f122` on 2026-12-19, `LibreHardwareMonitorLib` 0.9.6 used `LibreHardwareMonitor.PawnIo.PawnIo` (`IsInstalled`, `Version`, `IsLoaded`), rather than a `Computer` driver flag.

2. **Pre-Install Environment State (2026-12-19):**
   - Prior to the 2026-12-19 `namazso.PawnIO` installation, neither PawnIO nor HWiNFO shared memory existed on the machine, and `MSAcpi_ThermalZoneTemperature` remained unreadable in a non-elevated context.

3. **Post-Install Non-Elevated CLI Behavior (2026-12-19):**
   - After `namazso.PawnIO` `v2.2.0` was installed via `winget` (`exit=0`, `C:\Program Files\PawnIO` present with `PawnIOLib.dll` and `PawnIOUtil.exe`) on 2026-12-19, the non-elevated CLI (`isAdmin=False`) at `lenovo-fan-guard@8f8f122` (prior to `t15`) still fell back to `SystemTimesFallback` without printing `LastError`.

4. **`IsThermalThrottling` Semantics:**
   - As of `lenovo-fan-guard@8f8f122` on 2026-12-19, `IsThermalThrottling` in [src/LenovoFanGuard.Core/Telemetry/LibreHardwareTelemetryProvider.cs](../../src/LenovoFanGuard.Core/Telemetry/LibreHardwareTelemetryProvider.cs) only reported `true` when a sensor name contained `"Throttling"` and its value exceeded `0`; a `false` return value did not prove the absence of throttling.

## Updates Recorded on 2026-12-19 (`t15` `37d10df`, `t17` `6e0781c`, `t18`, `t19`)

5. **Diagnostic State Seam & Remediation Guidance (`t15`, `37d10df`):**
   - `t15` (`37d10df`) introduced `ProbeDiagnosticState` (`Ok`, `PawnIoMissing`, `InsufficientPrivileges`, `NoTemperatureSensors`, `OpenFailed`) on `ILibreHardwareProbe` / [src/LenovoFanGuard.Core/Telemetry/LibreHardwareProbe.cs](../../src/LenovoFanGuard.Core/Telemetry/LibreHardwareProbe.cs), paired with Chinese user guidance in `TelemetryStatusText.FormatProbeGuidance` ([src/LenovoFanGuard.Core/Telemetry/TelemetryStatusText.cs](../../src/LenovoFanGuard.Core/Telemetry/TelemetryStatusText.cs)) and CLI diagnostic reporting in [src/LenovoFanGuard.Cli/CliCommands.cs](../../src/LenovoFanGuard.Cli/CliCommands.cs).

6. **Rolling Runtime Telemetry Log & Test Baseline (`t17`, `6e0781c`):**
   - `t17` (`6e0781c`) added [src/LenovoFanGuard.Core/Diagnostics/RollingJsonlLogWriter.cs](../../src/LenovoFanGuard.Core/Diagnostics/RollingJsonlLogWriter.cs) and [src/LenovoFanGuard.Core/Diagnostics/RuntimeLogEntry.cs](../../src/LenovoFanGuard.Core/Diagnostics/RuntimeLogEntry.cs) to write sanitized snapshots, mode/fan transitions, `SleepGuardActive`, `ProbeDiagnosticState`, and `IsThermalThrottling` (preserving the same `false`-means-no-sensor-`> 0` caveat) to `%LocalAppData%\LenovoFanGuard\logs\runtime.jsonl` with `ReparsePoint` rejection.
   - At `t17` (`6e0781c`), full solution tests passed **456/456** (`exit=0`).

7. **Lite Packaging & Remaining `notCovered` Live Verification (`t18` / `t19`):**
   - `t18` ([docs/t18-轻量发布验证记录.md](../t18-轻量发布验证记录.md)) packaged `D:\3-huancun\lenovo-fan-guard-build\v1.1-lite\LenovoFanGuard.App.exe` (`5,134,516` bytes / `4.90 MiB`, SHA256 `1edb4251fb0e6757c0592bf37442d6e9369b4c064eca08ea6c20a95a0514a1d9`) with `IncludeNativeLibrariesForSelfExtract=true`.
   - As documented in [docs/t19-实机验证记录.md](../t19-实机验证记录.md), elevated (`isAdmin=True`) live verification of `v1.1-lite\LenovoFanGuard.App.exe` confirming real CPU Package/Core temperatures from `PawnIO` `v2.2.0`, Defender compatibility with `%TEMP%\.net\` extraction, and high-load `runtime.jsonl` capture remained `notCovered` as of 2026-12-19.

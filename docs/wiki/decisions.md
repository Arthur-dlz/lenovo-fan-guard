# Historical Decisions

Back to [index.md](index.md).

## 2026-12-19 Decisions

### 1. Adopt `namazso.PawnIO` over Legacy WinRing0 (Baseline `lenovo-fan-guard@8f8f122`)

- **Date:** 2026-12-19
- **Baseline:** `lenovo-fan-guard@8f8f122`
- **Decision:** The user decided to install `namazso.PawnIO` (installed `v2.2.0` via `winget` on 2026-12-19) to enable `LibreHardwareMonitorLib` 0.9.6 CPU temperature reading on Windows 11 instead of legacy WinRing0.
- **Related Findings:** See [telemetry-pawnio.md](telemetry-pawnio.md).

### 2. Switch Default Release Packaging to Framework-Dependent Lite

- **Date:** 2026-12-19
- **Decision:** The user decided to switch default release packaging from `--self-contained true` (~121 MB decimal / ~115.4 MiB, recorded in [docs/t9-发布验证记录.md](../t9-发布验证记录.md)) to framework-dependent lite (`--self-contained false`), targeting machines with `.NET 10` Windows Desktop Runtime (`10.0.16` observed on the development machine on 2026-12-19).
- **Outcome (`t18`):** Realized on 2026-12-19 in [docs/t18-轻量发布验证记录.md](../t18-轻量发布验证记录.md) (`D:\3-huancun\lenovo-fan-guard-build\v1.1-lite\LenovoFanGuard.App.exe`, `5,134,516` bytes / `4.90 MiB`, `-95.76%` vs `t9`).

### 3. Approve `docs/wiki/` Memory & Preserve `AGENTS.md` Routing Diff

- **Date:** 2026-12-19
- **Decision:** The user approved `docs/wiki/` as Chief of Staff historical memory and decided to keep the unstaged `AGENTS.md` MIMO routing diff untouched.

### 4. Serialize `t15`–`t19` After Adversarial Plan Review

- **Date:** 2026-12-19
- **Decision:** Adversarial plan review held parallel execution of `t15`, `t16`, and `t17` due to shared edits in [DashboardForm.cs](../../src/LenovoFanGuard.App/DashboardForm.cs) and [TrayApplicationContext.cs](../../src/LenovoFanGuard.App/TrayApplicationContext.cs); execution was serialized as `t15 -> t16 -> t17 -> t18 -> t19`.

## 2026-12-19 Execution Outcomes (`t15`–`t19`)

### 5. `t15` (`37d10df`) — PawnIO Diagnostic Seam & Guidance

- **Date:** 2026-12-19
- **Commit:** `37d10df` (`t15: PawnIO 诊断状态 Seam、中文引导、CLI 诊断与仪表盘可调布局`)
- **Outcome:** Added [ProbeDiagnosticState.cs](../../src/LenovoFanGuard.Core/Telemetry/ProbeDiagnosticState.cs), surfaced state/error diagnostics in [LibreHardwareProbe.cs](../../src/LenovoFanGuard.Core/Telemetry/LibreHardwareProbe.cs) and [CliCommands.cs](../../src/LenovoFanGuard.Cli/CliCommands.cs), added Chinese guidance in [TelemetryStatusText.cs](../../src/LenovoFanGuard.Core/Telemetry/TelemetryStatusText.cs), and made [DashboardForm.cs](../../src/LenovoFanGuard.App/DashboardForm.cs) layout resizable.

### 6. `t16` (`1694d43`) — Explicit Dashboard SleepGuard Controls & Mode Switching

- **Date:** 2026-12-19
- **Commit:** `1694d43` (`t16: 仪表盘显性挂机护航开关、风险提示条与模式快捷切换`)
- **Outcome:** Added [SleepGuardStatusText.cs](../../src/LenovoFanGuard.Core/Power/SleepGuardStatusText.cs) and exposed an explicit SleepGuard toggle, S0 standby risk banner, and quick mode switching directly in [DashboardForm.cs](../../src/LenovoFanGuard.App/DashboardForm.cs) and [TrayApplicationContext.cs](../../src/LenovoFanGuard.App/TrayApplicationContext.cs).

### 7. `t17` (`6e0781c`) — Rolling Local JSONL Runtime Diagnostics

- **Date:** 2026-12-19
- **Commit:** `6e0781c` (`t17: 滚动本地 JSONL 运行日志、reparse 防护与打开日志目录入口`)
- **Outcome:** Added [RollingJsonlLogWriter.cs](../../src/LenovoFanGuard.Core/Diagnostics/RollingJsonlLogWriter.cs) and [RuntimeLogEntry.cs](../../src/LenovoFanGuard.Core/Diagnostics/RuntimeLogEntry.cs) writing sanitized diagnostics to `%LocalAppData%\LenovoFanGuard\logs\runtime.jsonl` with ReparsePoint rejection and log-folder access in the UI; full solution tests passed **456/456** (`exit=0`) at `6e0781c`.

### 8. `t18` & `t19` — Lite Packaging Verification & Honest `notCovered` Handoff

- **Date:** 2026-12-19
- **Outcome:** `t18` verified the framework-dependent single-file `v1.1-lite` build (`5,134,516` bytes / `4.90 MiB`, SHA256 `1edb4251fb0e6757c0592bf37442d6e9369b4c064eca08ea6c20a95a0514a1d9`, see [docs/t18-轻量发布验证记录.md](../t18-轻量发布验证记录.md)). `t19` ([docs/t19-实机验证记录.md](../t19-实机验证记录.md)) archived empirically verified baseline facts and left elevated PawnIO live reading, unattended 5+ min screen-off `Event 506`/`507` comparison, high-load `runtime.jsonl` capture, and multi-DPI `DashboardForm` layout checks explicitly marked `notCovered`.

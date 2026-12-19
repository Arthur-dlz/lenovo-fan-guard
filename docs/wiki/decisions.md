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

### 3. Approve `docs/wiki/` Memory & Preserve `AGENTS.md` Routing Diff

- **Date:** 2026-12-19
- **Decision:** The user approved `docs/wiki/` as Chief of Staff historical memory and decided to keep the unstaged `AGENTS.md` MIMO routing diff untouched.

### 4. Serialize `t15`–`t19` After Adversarial Plan Review

- **Date:** 2026-12-19
- **Decision:** Adversarial plan review held parallel execution of `t15`, `t16`, and `t17` due to shared edits in [DashboardForm.cs](../../src/LenovoFanGuard.App/DashboardForm.cs) and [TrayApplicationContext.cs](../../src/LenovoFanGuard.App/TrayApplicationContext.cs); execution was serialized as `t15 -> t16 -> t17 -> t18 -> t19`.

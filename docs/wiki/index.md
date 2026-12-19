# Lenovo Fan Guard — Historical Wiki Index

> Initialized on 2026-12-19 at baseline `lenovo-fan-guard@8f8f122` and updated on 2026-12-19 through `t15`–`t19` (`37d10df`, `1694d43`, `6e0781c`) to archive dated historical decisions, runtime observations, and code-level findings rather than live specifications.

## Decisions & Architecture

- [decisions.md](decisions.md) — Dated user and architectural decisions recorded on 2026-12-19 (PawnIO adoption, framework-dependent lite packaging, wiki governance, serialized `t15 -> t16 -> t17 -> t18 -> t19` execution, and completed `t15`–`t19` outcomes).

## Subsystems & Field Findings

- [telemetry-pawnio.md](telemetry-pawnio.md) — Telemetry, `LibreHardwareMonitorLib` 0.9.6 / `PawnIO`, `ProbeDiagnosticState` (`t15`), `RollingJsonlLogWriter` (`t17`), and `v1.1-lite` (`t18`/`t19`) findings recorded on 2026-12-19.
- [sleepguard-s0.md](sleepguard-s0.md) — S0 Modern Standby (`Event 506`/`507`), `ES_DISPLAY_REQUIRED`, and `SleepGuardEnabled` findings observed on 2026-12-19 as of `lenovo-fan-guard@8f8f122`.

## Primary Source Records (Cited, Not Duplicated)

- [../t5-实机验证记录.md](../t5-实机验证记录.md) — Hardware and S0 `Kernel-Power` `Event 506`/`507` verification record cited by [sleepguard-s0.md](sleepguard-s0.md).
- [../t9-发布验证记录.md](../t9-发布验证记录.md) — Self-contained release sizing (`121,008,974` bytes / ~`115.4 MiB`) record cited by [decisions.md](decisions.md).
- [../t18-轻量发布验证记录.md](../t18-轻量发布验证记录.md) — Framework-dependent lite release (`v1.1-lite`, `5,134,516` bytes / `4.90 MiB`) verification record cited by [decisions.md](decisions.md) and [telemetry-pawnio.md](telemetry-pawnio.md).
- [../t19-实机验证记录.md](../t19-实机验证记录.md) — v1.1 stage empirical checks and `notCovered` live-desktop verification checklist cited by [decisions.md](decisions.md) and [telemetry-pawnio.md](telemetry-pawnio.md).

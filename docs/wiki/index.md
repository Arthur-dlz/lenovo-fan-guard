# Lenovo Fan Guard — Historical Wiki Index

> Initialized on 2026-12-19 at baseline `lenovo-fan-guard@8f8f122` to archive dated historical decisions, runtime observations, and code-level findings rather than live specifications.

## Decisions & Architecture

- [decisions.md](decisions.md) — Dated user and architectural decisions recorded on 2026-12-19 (PawnIO adoption, framework-dependent lite packaging, wiki governance, and serialized `t15 -> t16 -> t17 -> t18 -> t19` execution).

## Subsystems & Field Findings

- [telemetry-pawnio.md](telemetry-pawnio.md) — Telemetry and `LibreHardwareMonitorLib` 0.9.6 / `PawnIO` findings observed on 2026-12-19 as of `lenovo-fan-guard@8f8f122`.
- [sleepguard-s0.md](sleepguard-s0.md) — S0 Modern Standby (`Event 506`/`507`), `ES_DISPLAY_REQUIRED`, and `SleepGuardEnabled` findings observed on 2026-12-19 as of `lenovo-fan-guard@8f8f122`.

## Primary Source Records (Cited, Not Duplicated)

- [../t5-实机验证记录.md](../t5-实机验证记录.md) — Hardware and S0 `Kernel-Power` `Event 506`/`507` verification record cited by [sleepguard-s0.md](sleepguard-s0.md).
- [../t9-发布验证记录.md](../t9-发布验证记录.md) — Self-contained release sizing (~121 MB decimal / ~115.4 MiB) record cited by [decisions.md](decisions.md).

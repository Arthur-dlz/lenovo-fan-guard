# Telemetry & PawnIO Findings (`lenovo-fan-guard@8f8f122`)

Back to [index.md](index.md) · Related: [decisions.md](decisions.md).

## Findings Recorded on 2026-12-19 (`lenovo-fan-guard@8f8f122`)

1. **`LibreHardwareMonitorLib` 0.9.6 PawnIO API Surface:**
   - As of `lenovo-fan-guard@8f8f122` on 2026-12-19, `LibreHardwareMonitorLib` 0.9.6 used `LibreHardwareMonitor.PawnIo.PawnIo` (`IsInstalled`, `Version`, `IsLoaded`), rather than a `Computer` driver flag.

2. **Pre-Install Environment State (2026-12-19):**
   - Prior to the 2026-12-19 `namazso.PawnIO` installation, neither PawnIO nor HWiNFO shared memory existed on the machine, and `MSAcpi_ThermalZoneTemperature` remained unreadable in a non-elevated context.

3. **Post-Install Non-Elevated CLI Behavior (2026-12-19):**
   - After `namazso.PawnIO` `v2.2.0` was installed via `winget` on 2026-12-19 (`C:\Program Files\PawnIO` present), the non-elevated CLI (`isAdmin=False`) at `lenovo-fan-guard@8f8f122` still fell back to `SystemTimesFallback` without printing `LastError`.

4. **`IsThermalThrottling` Semantics:**
   - As of `lenovo-fan-guard@8f8f122` on 2026-12-19, `IsThermalThrottling` in [src/LenovoFanGuard.Core/Telemetry/LibreHardwareTelemetryProvider.cs](../../src/LenovoFanGuard.Core/Telemetry/LibreHardwareTelemetryProvider.cs) only reported `true` when a sensor name contained `"Throttling"` and its value exceeded `0`; a `false` return value did not prove the absence of throttling.

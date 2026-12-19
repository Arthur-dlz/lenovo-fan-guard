# SleepGuard & S0 Modern Standby Findings (`lenovo-fan-guard@8f8f122`)

Back to [index.md](index.md) · Related: [decisions.md](decisions.md).

## Findings Recorded on 2026-12-19 (`lenovo-fan-guard@8f8f122`)

1. **`SleepGuardEnabled` Default & UI Surface:**
   - As of `lenovo-fan-guard@8f8f122` on 2026-12-19, `ThermalPolicyConfig.SleepGuardEnabled` in [src/LenovoFanGuard.Core/Control/ThermalPolicyConfig.cs](../../src/LenovoFanGuard.Core/Control/ThermalPolicyConfig.cs) defaulted to `false`; the toggle existed only in the tray context menu ([src/LenovoFanGuard.App/TrayApplicationContext.cs](../../src/LenovoFanGuard.App/TrayApplicationContext.cs)), not on [src/LenovoFanGuard.App/DashboardForm.cs](../../src/LenovoFanGuard.App/DashboardForm.cs).

2. **Unattended Screen-Off & S0 Modern Standby Incident:**
   - On 2026-12-19, unattended screen-off without `ES_DISPLAY_REQUIRED` triggered S0 Modern Standby (`Event 506`); the user reported waking the machine to a hot chassis and loud fans.

3. **`BlackoutScreenForm` Temporary Wake Behavior:**
   - As of `lenovo-fan-guard@8f8f122` on 2026-12-19, [src/LenovoFanGuard.App/BlackoutScreenForm.cs](../../src/LenovoFanGuard.App/BlackoutScreenForm.cs) activated temporary `ES_DISPLAY_REQUIRED` without persisting `SleepGuardEnabled=true`.

4. **Windows Event Log Query Filter for S0 Transitions:**
   - On 2026-12-19, querying S0 `Event 506` transitions required `LogName="System"; ProviderName="Microsoft-Windows-Kernel-Power"; Id=506` (and `507`), referencing [docs/t5-实机验证记录.md](../t5-实机验证记录.md).

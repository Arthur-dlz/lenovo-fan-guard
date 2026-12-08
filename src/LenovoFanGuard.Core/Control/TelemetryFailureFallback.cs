using LenovoFanGuard.Core.Hardware;

namespace LenovoFanGuard.Core.Control;

/// <summary>
/// 传感器连续读取失败时的「是否回落」判据（纯逻辑，从 TrayApplicationContext 下沉）：
/// ForceMax（任意档）或 Auto 正处于强冷时必须回落安全策略；
/// Auto 已在 DYTC/EC 或 Normal 模式不重复切换。档位写入、托盘文案与持久化仍留在 App。
/// </summary>
public static class TelemetryFailureFallback
{
    public static bool ShouldFallBack(ThermalMode mode, FanLevel currentLevel)
        => mode == ThermalMode.ForceMax
           || (mode == ThermalMode.Auto && currentLevel == FanLevel.MaxCooling);
}

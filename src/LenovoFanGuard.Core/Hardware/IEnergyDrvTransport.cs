namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// <c>\\.\EnergyDrv</c> IOCTL 原始传输层（可 Mock）。协议与实测记录见
/// <c>docs/HARDWARE-PROTOCOL.md</c> 与 <c>docs/实机实测补充约束-2026-12-06.md</c>。
/// </summary>
public interface IEnergyDrvTransport
{
    /// <summary>IOCTL 0x831020C4：读强冷状态，实测 133=NORMAL / 3=FAST。</summary>
    uint ReadMaxCoolingState();

    /// <summary>IOCTL 0x831020C0：写 {6,1,1} 开强冷（FAST）/ {6,1,0} 恢复默认（NORMAL）。</summary>
    void WriteMaxCooling(bool enabled);

    /// <summary>IOCTL 0x8310213C Query 0x00000000：返回 DYTC 能力/状态（实测 0x50000101）。</summary>
    uint QueryDytc();

    /// <summary>IOCTL 0x8310213C GET 0x00000002：读当前 DYTC 性能档。</summary>
    uint GetDytcPerformance();

    /// <summary>IOCTL 0x8310213C SET 0x0012B001：写 DYTC 官方性能档。</summary>
    void SetDytcPerformance(uint mode);

    /// <summary>
    /// IOCTL 0x8310213C SET 0x0012B001：写回 DYTC 官方默认性能档。
    /// 退出/异常/传感器连续失败兜底时，强冷回落 NORMAL(0) 且 DYTC 回本档。
    /// </summary>
    void ResetDytcPerformance();
}

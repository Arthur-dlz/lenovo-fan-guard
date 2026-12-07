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

    /// <summary>
    /// IOCTL 0x8310213C GET 0x00000002：读当前 DYTC 性能档。
    /// 成功返回 true 并给出档位；任何读取失败（句柄失效、DeviceIoControl 报错等
    /// IOCTL/Win32 层失败）必须收敛为返回 false，不得抛异常——调用方依赖 false
    /// 跳过回写，抛异常会击穿退出兜底（与 <c>ITelemetryProvider</c>「不可用返回
    /// false、不阻塞 UI」的既有约定对称）。
    /// </summary>
    bool TryGetDytcPerformance(out uint mode);

    /// <summary>IOCTL 0x8310213C SET 0x0012B001：写 DYTC 性能档。</summary>
    void SetDytcPerformance(uint mode);

    /// <summary>
    /// IOCTL 0x8310213C SET：写回启动时 GET 成功读到的初始档位（initialMode）。
    /// 退出/异常/传感器连续失败兜底时，强冷回落 NORMAL(0) 且 DYTC 写回初始档。
    /// 启动时没读到初始档（<see cref="TryGetDytcPerformance"/> 返回 false）则不得调用
    /// 本方法——此时只停续保，不写任何 DYTC 值。
    /// </summary>
    void RestoreDytcPerformance(uint initialMode);
}

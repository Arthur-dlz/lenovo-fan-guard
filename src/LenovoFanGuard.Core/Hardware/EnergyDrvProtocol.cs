namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// <c>\\.\EnergyDrv</c> 协议常量（实测值见 <c>docs/HARDWARE-PROTOCOL.md</c>）。
/// 集中在此，避免实现层散落魔数。
/// </summary>
public static class EnergyDrvProtocol
{
    /// <summary>IOCTL 0x831020C0：写强冷（{6,1,1} 开 / {6,1,0} 关）。</summary>
    public const uint MaxCoolingWriteIoctl = 0x831020C0;

    /// <summary>IOCTL 0x831020C4：读强冷状态（读 uint32(14)）。</summary>
    public const uint MaxCoolingReadIoctl = 0x831020C4;

    /// <summary>强冷状态读取的输入参数：uint32(14)。</summary>
    public const uint MaxCoolingReadParameter = 14;

    /// <summary>强冷状态读值：NORMAL。</summary>
    public const uint MaxCoolingStateNormal = 133;

    /// <summary>强冷状态读值：FAST（全速）。</summary>
    public const uint MaxCoolingStateFast = 3;

    /// <summary>
    /// 把 IOCTL 0x831020C4 读到的原始 uint32 解码为 <see cref="MaxCoolingState"/>：
    /// 3 → Fast，133 → Normal，其余（含翻转未完成的中间值）→ Unknown。
    /// </summary>
    public static MaxCoolingState DecodeMaxCoolingState(uint raw)
        => raw switch
        {
            MaxCoolingStateFast => MaxCoolingState.Fast,
            MaxCoolingStateNormal => MaxCoolingState.Normal,
            _ => MaxCoolingState.Unknown,
        };

    /// <summary>IOCTL 0x8310213C：DYTC 查询/读写。</summary>
    public const uint DytcIoctl = 0x8310213C;

    /// <summary>DYTC Query 参数（实测返回 0x50000101）。</summary>
    public const uint DytcQuery = 0x00000000;

    /// <summary>DYTC Query 实测返回（能力/状态有效）。</summary>
    public const uint DytcQueryResult = 0x50000101;

    /// <summary>DYTC GET 性能档参数。</summary>
    public const uint DytcGet = 0x00000002;

    /// <summary>强冷写入 payload：{6, 1, enabled ? 1 : 0}。</summary>
    public static uint[] MaxCoolingPayload(bool enabled) => new[] { 6u, 1u, enabled ? 1u : 0u };

    /// <summary>
    /// DYTC 性能档 SET 请求值（实测返回 0x8012b01）。名字中的 SetRequest 表明它只是
    /// SET 写入值，不是「当前档位值」；本工具没有实测到出厂既有档位，不得赋予「默认」语义。
    /// </summary>
    public const uint DytcPerformanceSetRequest = 0x0012B001;

    /// <summary>DYTC SET 性能档的实测返回标志。</summary>
    public const uint DytcSetResult = 0x8012B01;
}

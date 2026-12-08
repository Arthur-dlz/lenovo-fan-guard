namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// <see cref="IEnergyDrvTransport"/> 的真实实现：按 <c>docs/HARDWARE-PROTOCOL.md</c>
/// 的实测协议映射到 DeviceIoControl 调用。
/// </summary>
public sealed class EnergyDrvTransport : IEnergyDrvTransport
{
    private readonly IEnergyDrvIo _io;

    public EnergyDrvTransport() : this(new Win32EnergyDrvIo())
    {
    }

    public EnergyDrvTransport(IEnergyDrvIo io)
    {
        ArgumentNullException.ThrowIfNull(io);
        _io = io;
    }

    public uint ReadMaxCoolingState()
        => _io.Invoke(
            EnergyDrvProtocol.MaxCoolingReadIoctl,
            new[] { EnergyDrvProtocol.MaxCoolingReadParameter },
            sizeof(uint));

    public void WriteMaxCooling(bool enabled)
        => _io.Invoke(
            EnergyDrvProtocol.MaxCoolingWriteIoctl,
            EnergyDrvProtocol.MaxCoolingPayload(enabled),
            0);

    public uint QueryDytc()
        => _io.Invoke(
            EnergyDrvProtocol.DytcIoctl,
            new[] { EnergyDrvProtocol.DytcQuery },
            sizeof(uint));

    public bool TryGetDytcPerformance(out uint mode)
    {
        mode = 0;
        try
        {
            return _io.TryInvoke(
                EnergyDrvProtocol.DytcIoctl,
                new[] { EnergyDrvProtocol.DytcGet },
                out mode);
        }
        catch
        {
            // 兜底：GET 失败不得抛，调用方依赖 false 跳过 DYTC 回写。
            mode = 0;
            return false;
        }
    }

    public void SetDytcPerformance(uint mode)
        => _io.Invoke(EnergyDrvProtocol.DytcIoctl, new[] { mode }, sizeof(uint));

    public void RestoreDytcPerformance(uint initialMode)
        => _io.Invoke(EnergyDrvProtocol.DytcIoctl, new[] { initialMode }, sizeof(uint));
}

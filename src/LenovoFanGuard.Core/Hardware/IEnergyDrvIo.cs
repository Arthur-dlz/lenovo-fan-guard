namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// <c>\\.\EnergyDrv</c> DeviceIoControl 的薄封装（可 Mock）。
/// 每次调用自行打开/关闭设备句柄。
/// </summary>
public interface IEnergyDrvIo
{
    /// <summary>
    /// 执行一次 DeviceIoControl；失败抛异常。输入为 uint32 数组，输出按 <paramref name="outputSize"/>
    /// 字节读取，不足 4 字节返回 0。
    /// </summary>
    uint Invoke(uint ioctl, uint[] input, uint outputSize);

    /// <summary>带失败语义的版本：任何 IO/Win32/权限/设备缺失失败返回 false，不抛。</summary>
    bool TryInvoke(uint ioctl, uint[] input, out uint output);
}

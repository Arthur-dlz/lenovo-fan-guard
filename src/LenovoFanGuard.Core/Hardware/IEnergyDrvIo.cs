namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// <c>\\.\EnergyDrv</c> DeviceIoControl 的薄封装（可 Mock）。
/// 每次调用自行打开/关闭设备句柄。
/// </summary>
public interface IEnergyDrvIo
{
    /// <summary>
    /// 执行一次 DeviceIoControl；失败抛异常。输入为 uint32 数组，语义按 <paramref name="outputSize"/> 分流：
    /// 写型（outputSize=0）不校验返回字节数、恒返 0（写成功时 bytesReturned=0 属正常，不误报失败）；
    /// 读型（outputSize&gt;=4）校验实际返回字节数，截断（不足 4 字节）抛 <see cref="System.ComponentModel.Win32Exception"/>，
    /// 正常时解码前 4 字节返回。
    /// </summary>
    uint Invoke(uint ioctl, uint[] input, uint outputSize);

    /// <summary>带失败语义的版本：任何 IO/Win32/权限/设备缺失失败返回 false，不抛。</summary>
    bool TryInvoke(uint ioctl, uint[] input, out uint output);
}

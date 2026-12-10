using System.ComponentModel;
using LenovoFanGuard.Core.Hardware;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// Win32EnergyDrvIo.DecodeOutput 校验分流契约（t13 必修-1）：
/// 写型 IOCTL（outputSize=0）成功时 bytesReturned=0 属正常，不得被 4 字节校验拦截——
/// DeviceIoControl 成功后抛错会把物理已写入报成失败，状态机全乱；
/// 读型（outputSize&gt;=4）保留截断校验语义：bytesReturned 不足 4 字节必须抛，
/// 不得静默按 0 返回（与真 NORMAL(133)/状态 0 不可分）。
/// </summary>
public sealed class Win32EnergyDrvIoTests
{
    [Fact]
    public void DecodeOutput_WriteTypeZeroOutputSize_ZeroBytesReturned_ReturnsZeroWithoutThrowing()
    {
        // 写型 IOCTL（如 WriteMaxCooling 经 EnergyDrvTransport.Invoke(..., 0)）：
        // 成功时 bytesReturned=0 属正常，返回 0 且不得抛。
        var result = Win32EnergyDrvIo.DecodeOutput(0, Array.Empty<byte>(), 0);

        Assert.Equal(0u, result);
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(3u)]
    public void DecodeOutput_ReadTypeTruncatedBytesReturned_ThrowsWin32Exception(uint bytesReturned)
    {
        // 读型截断（outputSize=4 但实际返回 0/3 字节）不得静默按 0 返回。
        var outputBytes = new byte[sizeof(uint)];

        Assert.Throws<Win32Exception>(() => Win32EnergyDrvIo.DecodeOutput(sizeof(uint), outputBytes, bytesReturned));
    }

    [Fact]
    public void DecodeOutput_ReadTypeFullBytesReturned_DecodesFirstFourBytes()
    {
        // 读型正常（4 字节全返）：解码前 4 字节（133 = NORMAL）。
        var outputBytes = new byte[] { 133, 0, 0, 0 };

        var result = Win32EnergyDrvIo.DecodeOutput(sizeof(uint), outputBytes, sizeof(uint));

        Assert.Equal(133u, result);
    }
}

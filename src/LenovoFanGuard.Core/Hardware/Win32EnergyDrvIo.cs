using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LenovoFanGuard.Core.Hardware;

/// <summary>真实 <c>\\.\EnergyDrv</c> DeviceIoControl 实现；每次调用打开/关闭句柄。</summary>
public sealed class Win32EnergyDrvIo : IEnergyDrvIo
{
    private const string DevicePath = @"\\.\EnergyDrv";
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint FileShareRead = 0x00000001;
    private const uint FileShareWrite = 0x00000002;
    private const uint OpenExisting = 3;

    public uint Invoke(uint ioctl, uint[] input, uint outputSize)
    {
        ArgumentNullException.ThrowIfNull(input);

        using var handle = OpenDevice();

        var inputBytes = new byte[input.Length * sizeof(uint)];
        Buffer.BlockCopy(input, 0, inputBytes, 0, inputBytes.Length);
        var outputBytes = new byte[outputSize];

        byte[]? inBuffer = inputBytes.Length == 0 ? null : inputBytes;
        byte[]? outBuffer = outputBytes.Length == 0 ? null : outputBytes;

        var succeeded = DeviceIoControl(
            handle, ioctl, inBuffer, (uint)inputBytes.Length,
            outBuffer, (uint)outputBytes.Length, out var bytesReturned, IntPtr.Zero);
        if (!succeeded)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        // 校验与解码按 outputSize 分流（t13 必修-1）：
        // 写型成功 bytesReturned=0 属正常，不得被 4 字节校验拦截——DeviceIoControl 成功后
        // 抛错会把物理已写入报成失败，状态机全乱；
        // 读型驱动截断不足 4 字节时不能静默按 0 返回（与真 NORMAL(133)/状态 0 不可分），
        // 消费方会按虚构硬件状态决策——必须校验实际返回字节数。
        return DecodeOutput(outputSize, outputBytes, bytesReturned);
    }

    /// <summary>
    /// 输出校验与解码纯函数（按 <paramref name="outputSize"/> 分流）：
    /// 0 = 写型 IOCTL，成功时 <paramref name="bytesReturned"/> 为 0 属正常，不校验、恒返 0；
    /// 其余 = 读型，<paramref name="bytesReturned"/> 不足 4 字节截断抛
    /// <see cref="Win32Exception"/>，正常时解码前 4 字节。
    /// </summary>
    internal static uint DecodeOutput(uint outputSize, byte[] outputBytes, uint bytesReturned)
    {
        if (outputSize == 0)
        {
            return 0;
        }

        if (bytesReturned < sizeof(uint))
        {
            throw new Win32Exception($"驱动返回字节数不足：{bytesReturned} < {sizeof(uint)}");
        }

        return BitConverter.ToUInt32(outputBytes, 0);
    }

    public bool TryInvoke(uint ioctl, uint[] input, out uint output)
    {
        output = 0;
        try
        {
            output = Invoke(ioctl, input, sizeof(uint));
            return true;
        }
        catch (Exception)
        {
            // 契约：任何读取失败（IO/Win32/权限/设备缺失/参数或缓冲区异常）一律收敛为
            // false，不得抛——GET 失败不得击穿退出兜底。具体失败原因由调用方按 false 处理。
            return false;
        }
    }

    private static SafeFileHandle OpenDevice()
    {
        var handle = CreateFileW(
            DevicePath,
            GenericRead | GenericWrite,
            FileShareRead | FileShareWrite,
            IntPtr.Zero,
            OpenExisting,
            0,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }

        return handle;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        byte[]? inBuffer,
        uint inBufferSize,
        byte[]? outBuffer,
        uint outBufferSize,
        out uint bytesReturned,
        IntPtr overlapped);
}

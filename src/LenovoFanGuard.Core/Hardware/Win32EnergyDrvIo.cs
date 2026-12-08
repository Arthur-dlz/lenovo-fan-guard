using System.ComponentModel;
using System.IO;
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
            outBuffer, (uint)outputBytes.Length, out _, IntPtr.Zero);
        if (!succeeded)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return outputBytes.Length < sizeof(uint) ? 0 : BitConverter.ToUInt32(outputBytes, 0);
    }

    public bool TryInvoke(uint ioctl, uint[] input, out uint output)
    {
        output = 0;
        try
        {
            output = Invoke(ioctl, input, sizeof(uint));
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (Win32Exception)
        {
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
        catch (EntryPointNotFoundException)
        {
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

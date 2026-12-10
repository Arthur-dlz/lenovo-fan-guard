using System.Runtime.InteropServices;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>真实 <c>GetSystemTimes</c> P/Invoke 实现。</summary>
public sealed class Win32SystemTimesSource : ISystemTimesSource
{
    public bool TryRead(out SystemTimesSample sample)
    {
        try
        {
            if (!GetSystemTimes(out var idle, out var kernel, out var user))
            {
                sample = default;
                return false;
            }

            sample = new SystemTimesSample(idle.ToTicks(), kernel.ToTicks(), user.ToTicks());
            return true;
        }
        catch (Exception)
        {
            // 契约：失败返回 false（含 DllNotFound/EntryPointNotFound 等绑定异常），不得抛。
            sample = default;
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;

        public ulong ToTicks() => ((ulong)High << 32) | Low;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);
}

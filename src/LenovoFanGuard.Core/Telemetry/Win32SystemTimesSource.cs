using System.Runtime.InteropServices;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>真实 <c>GetSystemTimes</c> P/Invoke 实现。</summary>
public sealed class Win32SystemTimesSource : ISystemTimesSource
{
    public bool TryRead(out SystemTimesSample sample)
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user))
        {
            sample = default;
            return false;
        }

        sample = new SystemTimesSample(idle.ToTicks(), kernel.ToTicks(), user.ToTicks());
        return true;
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

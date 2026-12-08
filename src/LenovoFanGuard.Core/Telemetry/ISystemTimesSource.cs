namespace LenovoFanGuard.Core.Telemetry;

/// <summary>GetSystemTimes 原始读数（单位 100ns）。</summary>
public readonly record struct SystemTimesSample(ulong Idle, ulong Kernel, ulong User);

/// <summary>GetSystemTimes 数据源（可 Mock）。</summary>
public interface ISystemTimesSource
{
    /// <summary>读取一次原始计数；失败返回 false。</summary>
    bool TryRead(out SystemTimesSample sample);
}

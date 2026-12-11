namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// HWiNFO 共享内存布局契约（Pack=1，2026-12-11 取证自开源参考实现 Seraksab/Hwinfo.SharedMemory.Net
/// SharedMemoryElements.cs/MappedSection.cs）。元素 stride 一律取 Header.SizeOfElement，
/// 禁止硬编码 264/316（HWiNFO 可能追加字段）。
/// </summary>
public static class HwInfoSharedMemoryLayout
{
    /// <summary>签名 "HWiS"（小端 u32 0x53695748）。</summary>
    public const uint Signature = 0x53695748;

    /// <summary>低于该版本的布局不解析（参考实现 MinVersion=2）。</summary>
    public const uint MinVersion = 2;

    public const int HeaderSize = 44;
    public const int HeaderSignatureOffset = 0;
    public const int HeaderVersionOffset = 4;
    public const int HeaderRevisionOffset = 8;
    public const int HeaderPollTimeOffset = 12;
    public const int HeaderSensorSectionOffsetOffset = 20;
    public const int HeaderSensorSizeOfElementOffset = 24;
    public const int HeaderSensorNumElementsOffset = 28;
    public const int HeaderReadingSectionOffsetOffset = 32;
    public const int HeaderReadingSizeOfElementOffset = 36;
    public const int HeaderReadingNumElementsOffset = 40;

    /// <summary>Sensor 元素最小长度（Id/Instance/NameOrig/NameUser）。</summary>
    public const int SensorElementMinSize = 264;
    public const int SensorIdOffset = 0;
    public const int SensorInstanceOffset = 4;
    public const int SensorNameOrigOffset = 8;
    public const int SensorNameUserOffset = 136;

    /// <summary>Reading 元素最小长度（Type..ValueAvg）。</summary>
    public const int ReadingElementMinSize = 316;
    public const int ReadingTypeOffset = 0;
    public const int ReadingSensorIndexOffset = 4;
    public const int ReadingIdOffset = 8;
    public const int ReadingLabelOrigOffset = 12;
    public const int ReadingLabelUserOffset = 140;
    public const int ReadingUnitOffset = 268;
    public const int ReadingValueOffset = 284;
    public const int ReadingValueMinOffset = 292;
    public const int ReadingValueMaxOffset = 300;
    public const int ReadingValueAvgOffset = 308;

    /// <summary>定长字符字段长度：Name/Label char[128]、Unit char[16]。</summary>
    public const int FixedNameLength = 128;
    public const int FixedUnitLength = 16;

    /// <summary>PollTime（Unix 秒）合法域下界：0001-01-01T00:00:00Z。</summary>
    public const long PollTimeMinUnixSeconds = -62135596800L;

    /// <summary>PollTime（Unix 秒）合法域上界：9999-12-31T23:59:59Z。</summary>
    public const long PollTimeMaxUnixSeconds = 253402300799L;

    /// <summary>PollTime 是否落在 0001–9999 合法域内；越域值不可信（不得判新鲜）。</summary>
    public static bool IsPollTimeInDomain(long pollTimeUnixSeconds)
        => pollTimeUnixSeconds is >= PollTimeMinUnixSeconds and <= PollTimeMaxUnixSeconds;
}

/// <summary>HWiNFO 读数类型（Reading.Type u32）；未知值归 <see cref="Other"/> 不抛错。</summary>
public enum HwInfoReadingType : uint
{
    None = 0,
    Temp = 1,
    Volt = 2,
    Fan = 3,
    Current = 4,
    Power = 5,
    Clock = 6,
    Usage = 7,
    Other = 8,
}

/// <summary>Sensor 段元素（NameOrig/NameUser 已按首个 NUL 截断）。</summary>
public sealed record HwInfoSensorElement(uint Id, uint Instance, string NameOrig, string NameUser);

/// <summary>Reading 段元素（Label/Unit 已按首个 NUL 截断）。</summary>
public sealed record HwInfoReadingElement(
    HwInfoReadingType Type,
    uint SensorIndex,
    uint Id,
    string LabelOrig,
    string LabelUser,
    string Unit,
    double Value,
    double ValueMin,
    double ValueMax,
    double ValueAvg);

/// <summary>
/// 一次共享内存解析结果。<see cref="PollTimeValid"/> 为 false 表示 PollTime 越 0001–9999
/// Unix 秒合法域（非法/不可信，调用方不得判新鲜）。
/// </summary>
public sealed record HwInfoSharedMemoryData(
    uint Version,
    uint Revision,
    long PollTime,
    bool PollTimeValid,
    IReadOnlyList<HwInfoSensorElement> Sensors,
    IReadOnlyList<HwInfoReadingElement> Readings);

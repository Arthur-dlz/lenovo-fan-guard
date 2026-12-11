using System.Buffers.Binary;
using System.Text;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// HWiNFO 共享内存纯解析器（byte[] → 结构化元素）：不做 IO、不抛业务异常，
/// 坏签名/低版本/越界/短映射一律安全返回 false；定长 char[] 按首个 NUL 截断（全 NUL 视空），
/// 字节按 Latin1 无损解码（中文标签匹配见 <see cref="HwInfoReadingMapper"/>）。
/// </summary>
public static class HwInfoSharedMemoryParser
{
    /// <summary>
    /// 解析一份共享内存字节副本；结构不合法返回 false 且 <paramref name="result"/> 为 null。
    /// stride 一律取 Header.SizeOfElement（≥ 最小布局），禁止硬编码 264/316。
    /// </summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out HwInfoSharedMemoryData? result)
    {
        result = null;

        if (data.Length < HwInfoSharedMemoryLayout.HeaderSize)
        {
            return false;
        }

        var signature = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderSignatureOffset));
        if (signature != HwInfoSharedMemoryLayout.Signature)
        {
            return false;
        }

        var version = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderVersionOffset));
        if (version < HwInfoSharedMemoryLayout.MinVersion)
        {
            return false;
        }

        var revision = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderRevisionOffset));
        var pollTime = BinaryPrimitives.ReadInt64LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderPollTimeOffset));

        var sensorSectionOffset = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderSensorSectionOffsetOffset));
        var sensorElementSize = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderSensorSizeOfElementOffset));
        var sensorCount = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderSensorNumElementsOffset));
        var readingSectionOffset = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderReadingSectionOffsetOffset));
        var readingElementSize = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderReadingSizeOfElementOffset));
        var readingCount = BinaryPrimitives.ReadUInt32LittleEndian(
            data.Slice(HwInfoSharedMemoryLayout.HeaderReadingNumElementsOffset));

        // stride 小于最小布局即损坏数据。
        if (sensorElementSize < HwInfoSharedMemoryLayout.SensorElementMinSize ||
            readingElementSize < HwInfoSharedMemoryLayout.ReadingElementMinSize)
        {
            return false;
        }

        // 越界/短映射安全返回 false：段范围必须完全落在 buffer 内（ulong 精确算式防溢出）。
        if (!IsRangeWithin(data.Length, sensorSectionOffset, sensorElementSize, sensorCount) ||
            !IsRangeWithin(data.Length, readingSectionOffset, readingElementSize, readingCount))
        {
            return false;
        }

        var sensors = new List<HwInfoSensorElement>((int)sensorCount);
        for (uint i = 0; i < sensorCount; i++)
        {
            var offset = (int)(sensorSectionOffset + (i * sensorElementSize));
            var id = BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.SensorIdOffset));
            var instance = BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.SensorInstanceOffset));
            var nameOrig = ReadFixedString(data, offset + HwInfoSharedMemoryLayout.SensorNameOrigOffset,
                HwInfoSharedMemoryLayout.FixedNameLength);
            var nameUser = ReadFixedString(data, offset + HwInfoSharedMemoryLayout.SensorNameUserOffset,
                HwInfoSharedMemoryLayout.FixedNameLength);
            sensors.Add(new HwInfoSensorElement(id, instance, nameOrig, nameUser));
        }

        var readings = new List<HwInfoReadingElement>((int)readingCount);
        for (uint i = 0; i < readingCount; i++)
        {
            var offset = (int)(readingSectionOffset + (i * readingElementSize));
            var rawType = BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.ReadingTypeOffset));
            var sensorIndex = BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.ReadingSensorIndexOffset));
            var id = BinaryPrimitives.ReadUInt32LittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.ReadingIdOffset));
            var labelOrig = ReadFixedString(data, offset + HwInfoSharedMemoryLayout.ReadingLabelOrigOffset,
                HwInfoSharedMemoryLayout.FixedNameLength);
            var labelUser = ReadFixedString(data, offset + HwInfoSharedMemoryLayout.ReadingLabelUserOffset,
                HwInfoSharedMemoryLayout.FixedNameLength);
            var unit = ReadFixedString(data, offset + HwInfoSharedMemoryLayout.ReadingUnitOffset,
                HwInfoSharedMemoryLayout.FixedUnitLength);
            var value = BinaryPrimitives.ReadDoubleLittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueOffset));
            var valueMin = BinaryPrimitives.ReadDoubleLittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueMinOffset));
            var valueMax = BinaryPrimitives.ReadDoubleLittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueMaxOffset));
            var valueAvg = BinaryPrimitives.ReadDoubleLittleEndian(
                data.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueAvgOffset));

            // 未知 ReadingType 归 Other 不抛错。
            var type = rawType <= (uint)HwInfoReadingType.Other
                ? (HwInfoReadingType)rawType
                : HwInfoReadingType.Other;

            readings.Add(new HwInfoReadingElement(
                type, sensorIndex, id, labelOrig, labelUser, unit, value, valueMin, valueMax, valueAvg));
        }

        result = new HwInfoSharedMemoryData(
            version,
            revision,
            pollTime,
            HwInfoSharedMemoryLayout.IsPollTimeInDomain(pollTime),
            sensors,
            readings);
        return true;
    }

    private static bool IsRangeWithin(int totalLength, uint offset, uint elementSize, uint count)
    {
        // t14 第二轮必修-1：(long)elementSize*count 在 unchecked 下可回绕负值绕过比较
        // （0xFFFFFFFF×0xFFFFFFFF → -8589934591），随后越界 Slice/负容量抛异常，违背
        // 「越界一律安全返回 false」契约。ulong 精确算式：最大乘积 (2³²-1)²+(2³²-1) < 2⁶⁴ 不回绕。
        var end = (ulong)offset + ((ulong)elementSize * count);
        return (ulong)offset <= (ulong)totalLength && end <= (ulong)totalLength;
    }

    /// <summary>定长字符字段：按首个 NUL 截断，全 NUL 视空；字节按 Latin1 无损解码。</summary>
    private static string ReadFixedString(ReadOnlySpan<byte> data, int offset, int length)
    {
        var field = data.Slice(offset, length);
        var nul = field.IndexOf((byte)0);
        if (nul >= 0)
        {
            field = field.Slice(0, nul);
        }

        return field.IsEmpty ? string.Empty : Encoding.Latin1.GetString(field);
    }
}

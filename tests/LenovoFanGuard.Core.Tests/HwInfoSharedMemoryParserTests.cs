using System.Buffers.Binary;
using System.Text;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// HWiNFO 共享内存手工构造字节块构造器（测试专用）：按布局契约写 Header+Sensor×N+Reading×N，
/// stride 可覆盖（模拟 HWiNFO 追加字段），供解析器/Provider 测试共用。
/// </summary>
internal static class HwInfoBlockBuilder
{
    public sealed record SensorSpec(uint Id, uint Instance, string NameOrig, string NameUser);

    public sealed record ReadingSpec(
        uint Type,
        uint SensorIndex,
        uint Id,
        string LabelOrig,
        string LabelUser,
        string Unit,
        double Value);

    public static byte[] Build(
        long pollTime,
        IReadOnlyList<SensorSpec>? sensors = null,
        IReadOnlyList<ReadingSpec>? readings = null,
        uint version = 2,
        uint revision = 1,
        uint sensorElementSize = HwInfoSharedMemoryLayout.SensorElementMinSize,
        uint readingElementSize = HwInfoSharedMemoryLayout.ReadingElementMinSize,
        uint? signatureOverride = null,
        int? totalLengthOverride = null)
    {
        sensors ??= Array.Empty<SensorSpec>();
        readings ??= Array.Empty<ReadingSpec>();

        const uint headerSize = HwInfoSharedMemoryLayout.HeaderSize;
        var sensorSectionOffset = headerSize;
        var readingSectionOffset = sensorSectionOffset + (uint)(sensors.Count * sensorElementSize);
        var computedLength = (int)(readingSectionOffset + (uint)(readings.Count * readingElementSize));
        var totalLength = totalLengthOverride ?? computedLength;

        var bytes = new byte[totalLength];
        var span = (Span<byte>)bytes;

        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderSignatureOffset,
            signatureOverride ?? HwInfoSharedMemoryLayout.Signature);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderVersionOffset, version);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderRevisionOffset, revision);
        BinaryPrimitives.WriteInt64LittleEndian(span.Slice(HwInfoSharedMemoryLayout.HeaderPollTimeOffset), pollTime);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderSensorSectionOffsetOffset, sensorSectionOffset);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderSensorSizeOfElementOffset, sensorElementSize);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderSensorNumElementsOffset, (uint)sensors.Count);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderReadingSectionOffsetOffset, readingSectionOffset);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderReadingSizeOfElementOffset, readingElementSize);
        WriteUInt32(span, HwInfoSharedMemoryLayout.HeaderReadingNumElementsOffset, (uint)readings.Count);

        for (var i = 0; i < sensors.Count; i++)
        {
            var s = sensors[i];
            var offset = (int)(sensorSectionOffset + (uint)(i * sensorElementSize));
            WriteUInt32(span, offset + HwInfoSharedMemoryLayout.SensorIdOffset, s.Id);
            WriteUInt32(span, offset + HwInfoSharedMemoryLayout.SensorInstanceOffset, s.Instance);
            WriteFixedString(span, offset + HwInfoSharedMemoryLayout.SensorNameOrigOffset,
                HwInfoSharedMemoryLayout.FixedNameLength, s.NameOrig);
            WriteFixedString(span, offset + HwInfoSharedMemoryLayout.SensorNameUserOffset,
                HwInfoSharedMemoryLayout.FixedNameLength, s.NameUser);
        }

        for (var i = 0; i < readings.Count; i++)
        {
            var r = readings[i];
            var offset = (int)(readingSectionOffset + (uint)(i * readingElementSize));
            WriteUInt32(span, offset + HwInfoSharedMemoryLayout.ReadingTypeOffset, r.Type);
            WriteUInt32(span, offset + HwInfoSharedMemoryLayout.ReadingSensorIndexOffset, r.SensorIndex);
            WriteUInt32(span, offset + HwInfoSharedMemoryLayout.ReadingIdOffset, r.Id);
            WriteFixedString(span, offset + HwInfoSharedMemoryLayout.ReadingLabelOrigOffset,
                HwInfoSharedMemoryLayout.FixedNameLength, r.LabelOrig);
            WriteFixedString(span, offset + HwInfoSharedMemoryLayout.ReadingLabelUserOffset,
                HwInfoSharedMemoryLayout.FixedNameLength, r.LabelUser);
            WriteFixedString(span, offset + HwInfoSharedMemoryLayout.ReadingUnitOffset,
                HwInfoSharedMemoryLayout.FixedUnitLength, r.Unit);
            BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueOffset), r.Value);
            BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueMinOffset), r.Value);
            BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueMaxOffset), r.Value);
            BinaryPrimitives.WriteDoubleLittleEndian(span.Slice(offset + HwInfoSharedMemoryLayout.ReadingValueAvgOffset), r.Value);
        }

        return bytes;
    }

    private static void WriteUInt32(Span<byte> span, int offset, uint value)
        => BinaryPrimitives.WriteUInt32LittleEndian(span.Slice(offset), value);

    private static void WriteFixedString(Span<byte> span, int offset, int length, string value)
    {
        var field = span.Slice(offset, length);
        field.Clear();
        // 与解析器 Latin1 无损口径一致：Latin1 编码写入，ASCII/中文 Latin1 形可往返。
        var encoded = Encoding.Latin1.GetBytes(value);
        var copy = Math.Min(encoded.Length, length);
        encoded.AsSpan(0, copy).CopyTo(field);
    }
}

/// <summary>
/// HWiNFO 共享内存解析契约（纯 byte[]，不碰真实映射）：偏移/stride/签名/版本/越界/
/// NUL 截断/未知 ReadingType 归 Other/PollTime 域校验。
/// </summary>
public sealed class HwInfoSharedMemoryParserTests
{
    private static HwInfoBlockBuilder.ReadingSpec Reading(
        uint type, string labelOrig, string labelUser, double value = 42.0, string unit = "x")
        => new(type, 0, 7, labelOrig, labelUser, unit, value);

    [Fact]
    public void TryParse_ReadsHeaderAndElements_AtContractedOffsets()
    {
        var bytes = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            sensors: new[]
            {
                new HwInfoBlockBuilder.SensorSpec(11, 0, "CPU [#0]: Intel", "CPU"),
                new HwInfoBlockBuilder.SensorSpec(12, 1, "CPU [#1]: Intel", "CPU2"),
            },
            readings: new[]
            {
                Reading(1, "CPU Package", "Package", 55.5, "°C"),
                Reading(5, "CPU Package Power", "Package Power", 28.3, "W"),
                Reading(7, "CPU Total", "Total", 42.5, "%"),
            });

        Assert.True(HwInfoSharedMemoryParser.TryParse(bytes, out var data));
        Assert.NotNull(data);
        Assert.Equal(2u, data!.Version);
        Assert.Equal(1u, data.Revision);
        Assert.Equal(1_800_000_000, data.PollTime);
        Assert.True(data.PollTimeValid);

        Assert.Equal(2, data.Sensors.Count);
        Assert.Equal(11u, data.Sensors[0].Id);
        Assert.Equal(0u, data.Sensors[0].Instance);
        Assert.Equal("CPU [#0]: Intel", data.Sensors[0].NameOrig);
        Assert.Equal("CPU", data.Sensors[0].NameUser);
        Assert.Equal(12u, data.Sensors[1].Id);
        Assert.Equal(1u, data.Sensors[1].Instance);
        Assert.Equal("CPU [#1]: Intel", data.Sensors[1].NameOrig);
        Assert.Equal("CPU2", data.Sensors[1].NameUser);

        Assert.Equal(3, data.Readings.Count);
        Assert.Equal(HwInfoReadingType.Temp, data.Readings[0].Type);
        Assert.Equal("CPU Package", data.Readings[0].LabelOrig);
        Assert.Equal("Package", data.Readings[0].LabelUser);
        Assert.Equal("°C", data.Readings[0].Unit);
        Assert.Equal(55.5, data.Readings[0].Value);
        Assert.Equal(HwInfoReadingType.Power, data.Readings[1].Type);
        Assert.Equal(28.3, data.Readings[1].Value);
        Assert.Equal(HwInfoReadingType.Usage, data.Readings[2].Type);
        Assert.Equal(42.5, data.Readings[2].Value);
    }

    [Fact]
    public void TryParse_WithElementSizeLargerThanMinimum_UsesHeaderStride()
    {
        // HWiNFO 可能追加字段：stride 必须取 Header.SizeOfElement，禁止硬编码 264/316。
        var bytes = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            sensors: new[]
            {
                new HwInfoBlockBuilder.SensorSpec(1, 0, "S0", "U0"),
                new HwInfoBlockBuilder.SensorSpec(2, 0, "S1", "U1"),
            },
            readings: new[]
            {
                Reading(1, "R0", "r0", 1.5),
                Reading(1, "R1", "r1", 2.5),
                Reading(1, "R2", "r2", 3.5),
            },
            sensorElementSize: 280,
            readingElementSize: 340);

        Assert.True(HwInfoSharedMemoryParser.TryParse(bytes, out var data));
        Assert.NotNull(data);
        Assert.Equal(2, data!.Sensors.Count);
        Assert.Equal("U1", data.Sensors[1].NameUser);
        Assert.Equal(3, data.Readings.Count);
        Assert.Equal("R2", data.Readings[2].LabelOrig);
        Assert.Equal(3.5, data.Readings[2].Value);
    }

    [Fact]
    public void TryParse_WithBadSignature_ReturnsFalse()
    {
        var bytes = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            signatureOverride: 0xDEADBEEF);

        Assert.False(HwInfoSharedMemoryParser.TryParse(bytes, out var data));
        Assert.Null(data);
    }

    [Fact]
    public void TryParse_WithVersionBelowMinimum_ReturnsFalse()
    {
        var bytes = HwInfoBlockBuilder.Build(pollTime: 1_800_000_000, version: 1);

        Assert.False(HwInfoSharedMemoryParser.TryParse(bytes, out var data));
        Assert.Null(data);
    }

    [Fact]
    public void TryParse_WithShortBufferOrOutOfRangeSections_ReturnsFalse()
    {
        // 短于 Header。
        Assert.False(HwInfoSharedMemoryParser.TryParse(new byte[10], out _));

        // 完整块被截断（reading 段越界）。
        var full = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            readings: new[] { Reading(1, "R0", "r0", 1.0) });
        Assert.False(HwInfoSharedMemoryParser.TryParse(full.AsSpan(0, full.Length - 5).ToArray(), out _));

        // 段范围超出映射（声明 count 过大）。
        var bogus = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            readings: new[] { Reading(1, "R0", "r0", 1.0) });
        BinaryPrimitives.WriteUInt32LittleEndian(
            bogus.AsSpan(HwInfoSharedMemoryLayout.HeaderReadingNumElementsOffset), 0xFFFF);
        Assert.False(HwInfoSharedMemoryParser.TryParse(bogus, out _));

        // stride 小于最小布局（损坏数据）：正常构造后补写 Header.stride 字段，
        // 避免构造器按越界 stride 写元素自身越界。
        var tinyStride = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            readings: new[] { Reading(1, "R0", "r0", 1.0) });
        BinaryPrimitives.WriteUInt32LittleEndian(
            tinyStride.AsSpan(HwInfoSharedMemoryLayout.HeaderReadingSizeOfElementOffset), 4);
        Assert.False(HwInfoSharedMemoryParser.TryParse(tinyStride, out _));
    }

    [Fact]
    public void TryParse_TruncatesFixedStringsAtFirstNul_AndTreatsAllNulAsEmpty()
    {
        // 中间 NUL 后忽略 / 全 NUL → 空（Label/User/Unit 同规则）。
        var bytes = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            readings: new[]
            {
                Reading(1, "ABC", "DEF", 1.0, unit: "°C"),
                Reading(1, "Label", string.Empty, 2.0, unit: string.Empty),
            });

        // 手工在第一元素 LabelOrig 中段插 NUL：写入 "AB\0C..."，解析应只得 "AB"。
        var readingSectionOffset = BinaryPrimitives.ReadUInt32LittleEndian(
            bytes.AsSpan(HwInfoSharedMemoryLayout.HeaderReadingSectionOffsetOffset));
        bytes[readingSectionOffset + HwInfoSharedMemoryLayout.ReadingLabelOrigOffset + 2] = 0;

        Assert.True(HwInfoSharedMemoryParser.TryParse(bytes, out var data));
        Assert.NotNull(data);
        Assert.Equal("AB", data!.Readings[0].LabelOrig);
        Assert.Equal("DEF", data.Readings[0].LabelUser);
        Assert.Equal("°C", data.Readings[0].Unit);
        // 全 NUL → 空串。
        Assert.Equal(string.Empty, data.Readings[1].LabelUser);
        Assert.Equal(string.Empty, data.Readings[1].Unit);
    }

    [Fact]
    public void TryParse_WithUnknownReadingType_MapsToOtherWithoutThrowing()
    {
        var bytes = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            readings: new[] { Reading(99, "Whatever", "W", 1.0) });

        Assert.True(HwInfoSharedMemoryParser.TryParse(bytes, out var data));
        Assert.NotNull(data);
        Assert.Equal(HwInfoReadingType.Other, data!.Readings[0].Type);
    }

    [Theory]
    [InlineData(-62135596801)] // 0001-01-01 前 1 秒
    [InlineData(253402300800)] // 9999-12-31 后 1 秒
    public void TryParse_WithPollTimeOutsideYear0001To9999Domain_MarksIllegal(long pollTime)
    {
        var bytes = HwInfoBlockBuilder.Build(pollTime: pollTime);

        Assert.True(HwInfoSharedMemoryParser.TryParse(bytes, out var data));
        Assert.NotNull(data);
        Assert.Equal(pollTime, data!.PollTime);
        Assert.False(data.PollTimeValid);
    }

    [Fact]
    public void TryParse_WithAllZeroBuffer_ReturnsFalse()
    {
        Assert.False(HwInfoSharedMemoryParser.TryParse(new byte[256], out _));
    }

    [Theory]
    [InlineData(true)] // Sensor 段
    [InlineData(false)] // Reading 段
    public void TryParse_WithElementSizeTimesCountOverflow_ReturnsFalseWithoutThrowing(bool corruptSensorSection)
    {
        // 评审必修（t14 第二轮必修-1）：(long)elementSize*count 在 unchecked 下可回绕负值
        // 绕过 IsRangeWithin（0xFFFFFFFF×0xFFFFFFFF → -8589934591），随后越界 Slice/负容量
        // 抛异常，违背『越界一律安全返回 false』契约。修法：ulong 精确算式（最大乘积 < 2^64）。
        var bytes = HwInfoBlockBuilder.Build(
            pollTime: 1_800_000_000,
            readings: new[] { Reading(1, "R0", "r0", 1.0) });

        if (corruptSensorSection)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(HwInfoSharedMemoryLayout.HeaderSensorSizeOfElementOffset), 0xFFFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(HwInfoSharedMemoryLayout.HeaderSensorNumElementsOffset), 0xFFFFFFFF);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(HwInfoSharedMemoryLayout.HeaderReadingSizeOfElementOffset), 0xFFFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(
                bytes.AsSpan(HwInfoSharedMemoryLayout.HeaderReadingNumElementsOffset), 0xFFFFFFFF);
        }

        var exception = Record.Exception(() =>
            Assert.False(HwInfoSharedMemoryParser.TryParse(bytes, out var data)));
        Assert.Null(exception); // 越界一律安全返回 false，不抛。
    }
}

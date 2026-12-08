using System.ComponentModel;
using LenovoFanGuard.Core.Hardware;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Hardware;

/// <summary>
/// EnergyDrvTransport 协议契约：双强冷 IOCTL 与 DYTC Query/GET/SET 的 ioctl、输入、
/// 输出尺寸正确；GET 失败或抛异常必须收敛为 false。使用 RecordingEnergyDrvIo，不碰真实设备。
/// </summary>
public sealed class EnergyDrvTransportTests
{
    private sealed class RecordingEnergyDrvIo : IEnergyDrvIo
    {
        public List<(uint Ioctl, uint[] Input, uint OutputSize)> Invocations { get; } = new();

        public Queue<uint> ReturnValues { get; } = new();

        public uint ReturnValue { get; set; }

        public bool TryInvokeResult { get; set; } = true;

        public uint TryInvokeOutput { get; set; }

        public Exception? ExceptionToThrow { get; set; }

        public uint Invoke(uint ioctl, uint[] input, uint outputSize)
        {
            Invocations.Add((ioctl, input.ToArray(), outputSize));
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            return ReturnValues.Count > 0 ? ReturnValues.Dequeue() : ReturnValue;
        }

        public bool TryInvoke(uint ioctl, uint[] input, out uint output)
        {
            Invocations.Add((ioctl, input.ToArray(), sizeof(uint)));
            if (ExceptionToThrow is not null)
            {
                throw ExceptionToThrow;
            }

            output = TryInvokeOutput;
            return TryInvokeResult;
        }
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan delta) => Now += delta;
    }

    [Fact]
    public void ReadMaxCoolingState_UsesC4WithInput14AndOutput4()
    {
        var io = new RecordingEnergyDrvIo { ReturnValue = EnergyDrvProtocol.MaxCoolingStateNormal };
        var transport = new EnergyDrvTransport(io);

        var state = transport.ReadMaxCoolingState();

        Assert.Equal(EnergyDrvProtocol.MaxCoolingStateNormal, state);
        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.MaxCoolingReadIoctl, call.Ioctl);
        Assert.Equal(new[] { EnergyDrvProtocol.MaxCoolingReadParameter }, call.Input);
        Assert.Equal((uint)sizeof(uint), call.OutputSize);
    }

    [Fact]
    public void WriteMaxCooling_Enabled_WritesC0WithPayload6_1_1()
    {
        var io = new RecordingEnergyDrvIo();
        var transport = new EnergyDrvTransport(io);

        transport.WriteMaxCooling(true);

        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.MaxCoolingWriteIoctl, call.Ioctl);
        Assert.Equal(new uint[] { 6, 1, 1 }, call.Input);
        Assert.Equal(0u, call.OutputSize);
    }

    [Fact]
    public void WriteMaxCooling_Disabled_WritesC0WithPayload6_1_0()
    {
        var io = new RecordingEnergyDrvIo();
        var transport = new EnergyDrvTransport(io);

        transport.WriteMaxCooling(false);

        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.MaxCoolingWriteIoctl, call.Ioctl);
        Assert.Equal(new uint[] { 6, 1, 0 }, call.Input);
        Assert.Equal(0u, call.OutputSize);
    }

    [Fact]
    public void QueryDytc_Uses213CWithZeroInputAndOutput4()
    {
        var io = new RecordingEnergyDrvIo { ReturnValue = EnergyDrvProtocol.DytcQueryResult };
        var transport = new EnergyDrvTransport(io);

        var result = transport.QueryDytc();

        Assert.Equal(EnergyDrvProtocol.DytcQueryResult, result);
        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.DytcIoctl, call.Ioctl);
        Assert.Equal(new[] { EnergyDrvProtocol.DytcQuery }, call.Input);
        Assert.Equal((uint)sizeof(uint), call.OutputSize);
    }

    [Fact]
    public void TryGetDytcPerformance_UsesGet2AndReturnsMode()
    {
        var io = new RecordingEnergyDrvIo { TryInvokeOutput = 0x1234u };
        var transport = new EnergyDrvTransport(io);

        Assert.True(transport.TryGetDytcPerformance(out var mode));

        Assert.Equal(0x1234u, mode);
        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.DytcIoctl, call.Ioctl);
        Assert.Equal(new[] { EnergyDrvProtocol.DytcGet }, call.Input);
    }

    [Fact]
    public void TryGetDytcPerformance_WhenIoReturnsFalse_ReturnsFalse()
    {
        var io = new RecordingEnergyDrvIo { TryInvokeResult = false };
        var transport = new EnergyDrvTransport(io);

        Assert.False(transport.TryGetDytcPerformance(out var mode));

        Assert.Equal(0u, mode);
    }

    [Fact]
    public void TryGetDytcPerformance_WhenIoThrows_ReturnsFalseWithoutThrowing()
    {
        var io = new RecordingEnergyDrvIo { ExceptionToThrow = new Win32Exception(5) };
        var transport = new EnergyDrvTransport(io);

        var exception = Record.Exception(() =>
        {
            Assert.False(transport.TryGetDytcPerformance(out _));
        });

        Assert.Null(exception);
    }

    [Fact]
    public void SetDytcPerformance_SendsRequestedMode()
    {
        var io = new RecordingEnergyDrvIo();
        var transport = new EnergyDrvTransport(io);

        transport.SetDytcPerformance(EnergyDrvProtocol.DytcPerformanceMode);

        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.DytcIoctl, call.Ioctl);
        Assert.Equal(new[] { EnergyDrvProtocol.DytcPerformanceMode }, call.Input);
        Assert.Equal((uint)sizeof(uint), call.OutputSize);
    }

    [Fact]
    public void RestoreDytcPerformance_SendsInitialMode()
    {
        var io = new RecordingEnergyDrvIo();
        var transport = new EnergyDrvTransport(io);
        const uint initialMode = 0x0000BEEF;

        transport.RestoreDytcPerformance(initialMode);

        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.DytcIoctl, call.Ioctl);
        Assert.Equal(new[] { initialMode }, call.Input);
        Assert.Equal((uint)sizeof(uint), call.OutputSize);
    }

    [Fact]
    public void ProtocolConstants_MatchMeasuredValues()
    {
        Assert.Equal(14u, EnergyDrvProtocol.MaxCoolingReadParameter);
        Assert.Equal(0x50000101u, EnergyDrvProtocol.DytcQueryResult);
        Assert.Equal(new uint[] { 6, 1, 1 }, EnergyDrvProtocol.MaxCoolingPayload(true));
        Assert.Equal(new uint[] { 6, 1, 0 }, EnergyDrvProtocol.MaxCoolingPayload(false));
    }

    [Fact]
    public void MaxCoolingState_ExposesNormalFastUnknown()
    {
        // 只断言成员存在，不锁数值（数值是实现细节，协议值由 Decode 测试锁定）。
        var values = Enum.GetValues<MaxCoolingState>();

        Assert.Contains(MaxCoolingState.Normal, values);
        Assert.Contains(MaxCoolingState.Fast, values);
        Assert.Contains(MaxCoolingState.Unknown, values);
    }

    [Fact]
    public void DecodeMaxCoolingState_MapsRawValues()
    {
        Assert.Equal(MaxCoolingState.Normal, EnergyDrvProtocol.DecodeMaxCoolingState(133));
        Assert.Equal(MaxCoolingState.Fast, EnergyDrvProtocol.DecodeMaxCoolingState(3));
        Assert.Equal(MaxCoolingState.Unknown, EnergyDrvProtocol.DecodeMaxCoolingState(0));
        Assert.Equal(MaxCoolingState.Unknown, EnergyDrvProtocol.DecodeMaxCoolingState(1));
        Assert.Equal(MaxCoolingState.Unknown, EnergyDrvProtocol.DecodeMaxCoolingState(uint.MaxValue));
    }

    [Fact]
    public void ReadMaxCoolingState_RawValuesDecodeThroughTransport()
    {
        var io = new RecordingEnergyDrvIo { ReturnValue = EnergyDrvProtocol.MaxCoolingStateFast };
        IEnergyDrvTransport transport = new EnergyDrvTransport(io);

        // 接口读 raw → 协议层解码：锁住枚举与 IEnergyDrvTransport.ReadMaxCoolingState() 的衔接。
        var decoded = EnergyDrvProtocol.DecodeMaxCoolingState(transport.ReadMaxCoolingState());

        Assert.Equal(MaxCoolingState.Fast, decoded);
    }

    [Fact]
    public void WaitForMaxCoolingState_ToleratesFlipDelay()
    {
        var io = new RecordingEnergyDrvIo();
        io.ReturnValues.Enqueue(0u); // 写入后翻转尚未完成：读到未知值。
        io.ReturnValues.Enqueue(EnergyDrvProtocol.MaxCoolingStateFast);
        var time = new ManualTimeProvider();
        var transport = new EnergyDrvTransport(io, time, time.Advance);
        var start = time.Now;

        var state = transport.WaitForMaxCoolingState(enabled: true);

        Assert.Equal(MaxCoolingState.Fast, state);
        Assert.Equal(TimeSpan.FromMilliseconds(50), time.Now - start);
        Assert.Equal(2, io.Invocations.Count);
    }

    [Fact]
    public void WaitForMaxCoolingState_TimesOutAndReturnsLastState()
    {
        var io = new RecordingEnergyDrvIo(); // 始终返回 0 → Unknown。
        var time = new ManualTimeProvider();
        var transport = new EnergyDrvTransport(io, time, time.Advance);
        var start = time.Now;

        var state = transport.WaitForMaxCoolingState(enabled: true);

        Assert.Equal(MaxCoolingState.Unknown, state);
        Assert.True(time.Now - start >= TimeSpan.FromMilliseconds(200), "应按默认 200ms 超时返回");
    }

    [Fact]
    public void WaitForMaxCoolingState_NormalFromDisabledWrite()
    {
        var io = new RecordingEnergyDrvIo();
        io.ReturnValues.Enqueue(0u);
        io.ReturnValues.Enqueue(EnergyDrvProtocol.MaxCoolingStateNormal);
        var time = new ManualTimeProvider();
        var transport = new EnergyDrvTransport(io, time, time.Advance);

        var state = transport.WaitForMaxCoolingState(enabled: false);

        Assert.Equal(MaxCoolingState.Normal, state);
    }
}

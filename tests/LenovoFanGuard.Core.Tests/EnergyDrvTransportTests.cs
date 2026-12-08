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

            return ReturnValue;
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
}

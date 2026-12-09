using System.ComponentModel;
using System.Reflection;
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
        private long _timestamp;

        public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow() => Now;

        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan delta)
        {
            Now += delta;
            _timestamp += delta.Ticks;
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

        Assert.True(transport.WriteMaxCooling(true));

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

        Assert.True(transport.WriteMaxCooling(false));

        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.MaxCoolingWriteIoctl, call.Ioctl);
        Assert.Equal(new uint[] { 6, 1, 0 }, call.Input);
        Assert.Equal(0u, call.OutputSize);
    }

    [Fact]
    public void WriteMaxCooling_WhenIoThrows_ReturnsFalseWithoutThrowing()
    {
        var io = new RecordingEnergyDrvIo { ExceptionToThrow = new Win32Exception(5) };
        var transport = new EnergyDrvTransport(io);

        var exception = Record.Exception(() => Assert.False(transport.WriteMaxCooling(true)));

        Assert.Null(exception);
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

        Assert.True(transport.SetDytcPerformance(EnergyDrvProtocol.DytcPerformanceSetRequest));

        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.DytcIoctl, call.Ioctl);
        Assert.Equal(new[] { EnergyDrvProtocol.DytcPerformanceSetRequest }, call.Input);
        Assert.Equal((uint)sizeof(uint), call.OutputSize);
    }

    [Fact]
    public void SetDytcPerformance_WhenIoThrows_ReturnsFalseWithoutThrowing()
    {
        var io = new RecordingEnergyDrvIo { ExceptionToThrow = new Win32Exception(5) };
        var transport = new EnergyDrvTransport(io);

        var exception = Record.Exception(() => Assert.False(transport.SetDytcPerformance(0x1234u)));

        Assert.Null(exception);
    }

    [Fact]
    public void RestoreDytcPerformance_SendsInitialMode()
    {
        var io = new RecordingEnergyDrvIo();
        var transport = new EnergyDrvTransport(io);
        const uint initialMode = 0x0000BEEF;

        Assert.True(transport.RestoreDytcPerformance(initialMode));

        var call = Assert.Single(io.Invocations);
        Assert.Equal(EnergyDrvProtocol.DytcIoctl, call.Ioctl);
        Assert.Equal(new[] { initialMode }, call.Input);
        Assert.Equal((uint)sizeof(uint), call.OutputSize);
    }

    [Fact]
    public void RestoreDytcPerformance_NullInitial_WritesNothingAndReturnsTrue()
    {
        var io = new RecordingEnergyDrvIo();
        var transport = new EnergyDrvTransport(io);

        // uint? 为 null = 启动 GET 没读到初始档：只停续保，不写任何 DYTC 值。
        Assert.True(transport.RestoreDytcPerformance(null));
        Assert.Empty(io.Invocations);
    }

    [Fact]
    public void RestoreDytcPerformance_WhenIoThrows_ReturnsFalseWithoutThrowing()
    {
        var io = new RecordingEnergyDrvIo { ExceptionToThrow = new Win32Exception(5) };
        var transport = new EnergyDrvTransport(io);

        var exception = Record.Exception(() => Assert.False(transport.RestoreDytcPerformance(0x0000BEEFu)));

        Assert.Null(exception);
    }

    [Fact]
    public void Win32EnergyDrvIo_TryInvoke_NonDeviceFailure_ReturnsFalseWithoutThrowing()
    {
        // ArgumentNullException 不属旧的五类 catch；构建期在打开设备前抛出，不碰硬件。
        // 锁住「任何失败收敛为 false」的契约口径。
        var io = new Win32EnergyDrvIo();

        var exception = Record.Exception(() => Assert.False(io.TryInvoke(EnergyDrvProtocol.DytcIoctl, null!, out _)));

        Assert.Null(exception);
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
    public void ProtocolConstants_LockDocumentedLiterals()
    {
        // 逐字锁 docs/HARDWARE-PROTOCOL.md §2/§3 的实测常量：现有断言多为“常量对常量”，
        // 常量被整体改错时抓不到；这里用字面量作为独立事实源。协议变化必须同步改文档与本测试。
        Assert.Equal(0x831020C0u, EnergyDrvProtocol.MaxCoolingWriteIoctl);
        Assert.Equal(0x831020C4u, EnergyDrvProtocol.MaxCoolingReadIoctl);
        Assert.Equal(0x8310213Cu, EnergyDrvProtocol.DytcIoctl);
        Assert.Equal(14u, EnergyDrvProtocol.MaxCoolingReadParameter);
        Assert.Equal(133u, EnergyDrvProtocol.MaxCoolingStateNormal);
        Assert.Equal(3u, EnergyDrvProtocol.MaxCoolingStateFast);
        Assert.Equal(0x00000000u, EnergyDrvProtocol.DytcQuery);
        Assert.Equal(0x00000002u, EnergyDrvProtocol.DytcGet);
        Assert.Equal(0x0012B001u, EnergyDrvProtocol.DytcPerformanceSetRequest);
        Assert.Equal(0x8012B01u, EnergyDrvProtocol.DytcSetResult);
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
    public void DecodeMaxCoolingState_HasFixedPublicStaticSignature()
    {
        // 锁定卡面签名 public static MaxCoolingState DecodeMaxCoolingState(uint raw)：
        // 只锁形态，不锁枚举数值（数值由 DecodeMaxCoolingState_MapsRawValues 与 Theory 覆盖）。
        var method = typeof(EnergyDrvProtocol).GetMethod(
            "DecodeMaxCoolingState",
            BindingFlags.Public | BindingFlags.Static);

        Assert.NotNull(method);
        Assert.Equal(typeof(MaxCoolingState), method!.ReturnType);
        var parameters = method.GetParameters();
        Assert.Single(parameters);
        Assert.Equal(typeof(uint), parameters[0].ParameterType);
    }

    [Theory]
    [InlineData(133u, MaxCoolingState.Normal)] // 实测协议值：133=NORMAL
    [InlineData(3u, MaxCoolingState.Fast)]     // 实测协议值：3=FAST（强冷）
    [InlineData(0u, MaxCoolingState.Unknown)]  // EC 翻转未完成的中间值
    public void ReadMaxCoolingState_RawValuesDecodeThroughTransport(uint raw, MaxCoolingState expected)
    {
        var io = new RecordingEnergyDrvIo { ReturnValue = raw };
        IEnergyDrvTransport transport = new EnergyDrvTransport(io);

        // 接口读 raw → 协议层解码：锁住枚举与 IEnergyDrvTransport.ReadMaxCoolingState() 的衔接。
        var decoded = EnergyDrvProtocol.DecodeMaxCoolingState(transport.ReadMaxCoolingState());

        Assert.Equal(expected, decoded);
    }

    [Fact]
    public void WaitForMaxCoolingState_ToleratesFlipDelay()
    {
        var io = new RecordingEnergyDrvIo();
        io.ReturnValues.Enqueue(0u); // 写入后翻转尚未完成：读到未知值。
        io.ReturnValues.Enqueue(EnergyDrvProtocol.MaxCoolingStateFast);
        var time = new ManualTimeProvider();
        var transport = new EnergyDrvTransport(io, time, time.Advance);

        var state = transport.WaitForMaxCoolingState(enabled: true);

        // 只锁行为：容忍先 Unknown 后 Fast，且确实发生过重读；不锁轮询间隔/次数等实现细节。
        Assert.Equal(MaxCoolingState.Fast, state);
        Assert.True(io.Invocations.Count >= 2, "翻转延迟应触发至少一次重读");
    }

    [Fact]
    public void WaitForMaxCoolingState_FirstReadHitsTarget_ReturnsImmediately()
    {
        var io = new RecordingEnergyDrvIo();
        io.ReturnValues.Enqueue(EnergyDrvProtocol.MaxCoolingStateFast);
        var time = new ManualTimeProvider();
        var transport = new EnergyDrvTransport(io, time, time.Advance);
        var start = time.Now;

        var state = transport.WaitForMaxCoolingState(enabled: true);

        // 首读即命中：while 条件短路，不得再睡眠/重读。
        Assert.Equal(MaxCoolingState.Fast, state);
        Assert.Single(io.Invocations);
        Assert.Equal(start, time.Now);
    }

    [Fact]
    public void WaitForMaxCoolingState_NegativeTimeout_ThrowsBeforeAnyRead()
    {
        var io = new RecordingEnergyDrvIo();
        io.ReturnValues.Enqueue(EnergyDrvProtocol.MaxCoolingStateFast); // 校验缺失时旧实现可短路返回，避免测试挂起
        var transport = new EnergyDrvTransport(io, new ManualTimeProvider(), _ => { });

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            transport.WaitForMaxCoolingState(enabled: true, timeout: TimeSpan.FromMilliseconds(-1)));
        Assert.Empty(io.Invocations);
    }

    [Fact]
    public void WaitForMaxCoolingState_NonPositivePollInterval_ThrowsBeforeAnyRead()
    {
        var io = new RecordingEnergyDrvIo();
        io.ReturnValues.Enqueue(EnergyDrvProtocol.MaxCoolingStateFast); // 校验缺失时旧实现可短路返回，避免测试挂起
        var transport = new EnergyDrvTransport(io, new ManualTimeProvider(), _ => { });

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            transport.WaitForMaxCoolingState(enabled: true, pollInterval: TimeSpan.Zero));
        Assert.Empty(io.Invocations);
    }

    [Fact]
    public void WaitForMaxCoolingState_PollIntervalLongerThanTimeout_DoesNotOvershoot()
    {
        var io = new RecordingEnergyDrvIo(); // 始终 Unknown，必然走到超时。
        var time = new ManualTimeProvider();
        var transport = new EnergyDrvTransport(io, time, time.Advance);
        var start = time.Now;
        var timeout = TimeSpan.FromMilliseconds(100);

        var state = transport.WaitForMaxCoolingState(
            enabled: true,
            timeout: timeout,
            pollInterval: TimeSpan.FromMilliseconds(500));

        Assert.Equal(MaxCoolingState.Unknown, state);
        Assert.True(time.Now - start <= timeout, "阻塞时长不得超过 timeout（轮询间隔需按剩余时间钳制）");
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

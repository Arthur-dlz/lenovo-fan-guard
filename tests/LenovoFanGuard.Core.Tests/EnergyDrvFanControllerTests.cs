using System.ComponentModel;
using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Hardware;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Hardware;

/// <summary>
/// EnergyDrvFanController 契约：初始 DYTC 档捕获、三级切换、8.95s 强冷续保、
/// 30s DYTC 续保、退出兜底顺序与 3h 安全超时。使用 Fake 传输与可控时钟。
/// </summary>
public sealed class EnergyDrvFanControllerTests
{
    private sealed class FakeTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeEnergyDrvTransport : IEnergyDrvTransport
    {
        public List<string> Calls { get; } = new();

        public bool GetSucceeds { get; set; }

        public uint InitialMode { get; set; } = EnergyDrvProtocol.DytcPerformanceSetRequest;

        public bool WriteMaxCoolingSucceeds { get; set; } = true;

        public bool SetDytcSucceeds { get; set; } = true;

        public bool RestoreDytcSucceeds { get; set; } = true;

        public uint ReadMaxCoolingState()
        {
            Calls.Add("read");
            return EnergyDrvProtocol.MaxCoolingStateNormal;
        }

        public bool WriteMaxCooling(bool enabled)
        {
            Calls.Add(enabled ? "fast" : "normal");
            return WriteMaxCoolingSucceeds;
        }

        public uint QueryDytc()
        {
            Calls.Add("query");
            return EnergyDrvProtocol.DytcQueryResult;
        }

        public bool TryGetDytcPerformance(out uint mode)
        {
            Calls.Add("get");
            mode = InitialMode;
            return GetSucceeds;
        }

        public bool SetDytcPerformance(uint mode)
        {
            Calls.Add($"set:0x{mode:X}");
            return SetDytcSucceeds;
        }

        public bool RestoreDytcPerformance(uint? initialMode)
        {
            if (initialMode is { } mode)
            {
                Calls.Add($"restore:0x{mode:X}");
            }

            return RestoreDytcSucceeds;
        }
    }

    [Fact]
    public void Constructor_GetSucceeds_RestoreDefaultWritesInitialBack()
    {
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        controller.RestoreDefault();

        Assert.Equal(new[] { "get", "normal", "restore:0xBEEF" }, transport.Calls);
        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
    }

    [Fact]
    public void Constructor_GetFails_RestoreDefaultWritesNoDytcValue()
    {
        var transport = new FakeEnergyDrvTransport { GetSucceeds = false };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        controller.RestoreDefault();

        Assert.Equal(new[] { "get", "normal" }, transport.Calls);
    }

    [Fact]
    public void SetLevel_MaxCooling_WritesFastAndSetsCurrentLevel()
    {
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        controller.SetLevel(FanLevel.MaxCooling);

        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);
        Assert.Equal(new[] { "get", "fast" }, transport.Calls);
    }

    [Fact]
    public void SetLevel_DytcPerformance_WritesNormalThenSetPerformanceMode()
    {
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        controller.SetLevel(FanLevel.DytcPerformance);

        Assert.Equal(FanLevel.DytcPerformance, controller.CurrentLevel);
        Assert.Equal(new[] { "get", "normal", "set:0x12B001" }, transport.Calls);
    }

    [Fact]
    public void SetLevel_EcAuto_WritesOnlyNormal()
    {
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        controller.SetLevel(FanLevel.EcAuto);

        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
        Assert.Equal(new[] { "get", "normal" }, transport.Calls);
    }

    [Fact]
    public void Tick_BeforeRefreshInterval_DoesNotRefresh()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += TimeSpan.FromSeconds(8.949);
        controller.Tick();

        Assert.Equal(new[] { "get", "fast" }, transport.Calls);
    }

    [Fact]
    public void Tick_AtRefreshInterval_WritesNormalThenFast()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += TimeSpan.FromSeconds(8.950);
        controller.Tick();

        Assert.Equal(new[] { "get", "fast", "normal", "fast" }, transport.Calls);
    }

    [Fact]
    public void SessionEndingGate_BlocksFurtherTickWrites()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, time);
        var coordinator = new ShutdownCoordinator();

        // 收尾前：SetLevel 写 FAST；8.95s 后 Tick 本会 NORMAL→FAST 续保。
        // 用精确全序列锁死「Tick 路径确实会写硬件」，避免只断言“包含 fast”被 SetLevel 混淆。
        Assert.True(coordinator.TryRunTimerTick(() => controller.SetLevel(FanLevel.MaxCooling)));
        time.Now += TimeSpan.FromSeconds(8.950);
        Assert.True(coordinator.TryRunTimerTick(controller.Tick));
        Assert.Equal(new[] { "get", "fast", "normal", "fast" }, transport.Calls);

        coordinator.BeginSessionEnding();
        var writesAtEnding = transport.Calls.Count;

        // 60s 是任意正时长（远小于 3h 安全超时）：8.95s 已足够触发续保，
        // 收尾后同一 Tick 必须被闸门拒绝，传输不得新增任何 FAST/DYTC 写入。
        time.Now += TimeSpan.FromSeconds(60);
        Assert.False(coordinator.TryRunTimerTick(controller.Tick));
        Assert.Equal(writesAtEnding, transport.Calls.Count);
    }

    [Fact]
    public void Tick_SkippingTwoPeriods_RefreshesOnlyOnce()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += TimeSpan.FromSeconds(30);
        controller.Tick();
        controller.Tick();

        Assert.Equal(new[] { "get", "fast", "normal", "fast" }, transport.Calls);
    }

    [Fact]
    public void Tick_Dytc_RefreshesAfter30Seconds()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.DytcPerformance);

        time.Now += TimeSpan.FromSeconds(30);
        controller.Tick();

        Assert.Equal(new[] { "get", "normal", "set:0x12B001", "set:0x12B001" }, transport.Calls);
    }

    [Fact]
    public void Tick_EcAuto_DoesNothing()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.EcAuto);
        var countAfterSetLevel = transport.Calls.Count;

        time.Now += TimeSpan.FromHours(1);
        controller.Tick();

        Assert.Equal(countAfterSetLevel, transport.Calls.Count);
    }

    [Fact]
    public void RestoreDefault_StopsRefreshAndSubsequentTickDoesNothing()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = false };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        controller.RestoreDefault();

        Assert.Equal(new[] { "get", "fast", "normal" }, transport.Calls);
        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);

        time.Now += TimeSpan.FromHours(1);
        controller.Tick();

        Assert.Equal(new[] { "get", "fast", "normal" }, transport.Calls);
    }

    [Fact]
    public void Tick_AfterSafetyTimeout_RestoresDefaultAndFlagsTimeout()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += TimeSpan.FromHours(3);
        controller.Tick();

        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
        Assert.True(controller.MaxCoolingTimedOut);
        Assert.Equal(new[] { "get", "fast", "normal", "restore:0xBEEF" }, transport.Calls);

        time.Now += TimeSpan.FromHours(1);
        controller.Tick();

        Assert.Equal(4, transport.Calls.Count);
    }

    [Fact]
    public void SetLevel_InvalidEnum_Throws()
    {
        var controller = new EnergyDrvFanController(new FakeEnergyDrvTransport(), new FakeTimeProvider());

        Assert.Throws<ArgumentOutOfRangeException>(() => controller.SetLevel((FanLevel)99));
    }

    [Fact]
    public void RemainingMaxCoolingTime_InitialLevel_IsNull()
    {
        var controller = new EnergyDrvFanController(new FakeEnergyDrvTransport(), new FakeTimeProvider());

        Assert.Null(controller.RemainingMaxCoolingTime);
    }

    [Fact]
    public void RemainingMaxCoolingTime_AfterSetMaxCooling_IsConfiguredSafetyTimeout()
    {
        var time = new FakeTimeProvider();
        var controller = new EnergyDrvFanController(new FakeEnergyDrvTransport(), time);

        controller.SetLevel(FanLevel.MaxCooling);

        Assert.Equal(controller.MaxCoolingSafetyTimeout, controller.RemainingMaxCoolingTime);
    }

    [Fact]
    public void RemainingMaxCoolingTime_AfterOneHour_IsTimeoutMinusOneHour()
    {
        var time = new FakeTimeProvider();
        var controller = new EnergyDrvFanController(new FakeEnergyDrvTransport(), time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += TimeSpan.FromHours(1);

        Assert.Equal(controller.MaxCoolingSafetyTimeout - TimeSpan.FromHours(1), controller.RemainingMaxCoolingTime);
    }

    [Fact]
    public void RemainingMaxCoolingTime_AtDeadlineBeforeTick_IsZero()
    {
        var time = new FakeTimeProvider();
        var controller = new EnergyDrvFanController(new FakeEnergyDrvTransport(), time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += controller.MaxCoolingSafetyTimeout;

        Assert.Equal(TimeSpan.Zero, controller.RemainingMaxCoolingTime);
    }

    [Fact]
    public void RemainingMaxCoolingTime_AfterTimeoutTick_IsNull()
    {
        var time = new FakeTimeProvider();
        var controller = new EnergyDrvFanController(new FakeEnergyDrvTransport(), time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += controller.MaxCoolingSafetyTimeout;
        controller.Tick();

        Assert.Null(controller.RemainingMaxCoolingTime);
    }

    [Fact]
    public void RemainingMaxCoolingTime_CustomTwoHourTimeout_IsTwoHoursThenZero()
    {
        var time = new FakeTimeProvider();
        var controller = new EnergyDrvFanController(
            new FakeEnergyDrvTransport(),
            time,
            maxCoolingSafetyTimeout: TimeSpan.FromHours(2));

        controller.SetLevel(FanLevel.MaxCooling);
        Assert.Equal(TimeSpan.FromHours(2), controller.RemainingMaxCoolingTime);

        time.Now += TimeSpan.FromHours(2);
        Assert.Equal(TimeSpan.Zero, controller.RemainingMaxCoolingTime);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Constructor_SafetyTimeoutOutsideTwoToFourHours_Throws(int hours)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EnergyDrvFanController(
            new FakeEnergyDrvTransport(),
            new FakeTimeProvider(),
            TimeSpan.FromHours(hours)));
    }

    [Fact]
    public void Constructor_FourHourSafetyTimeout_IsAccepted()
    {
        var controller = new EnergyDrvFanController(
            new FakeEnergyDrvTransport(),
            new FakeTimeProvider(),
            TimeSpan.FromHours(4));

        Assert.Equal(TimeSpan.FromHours(4), controller.MaxCoolingSafetyTimeout);
    }

    [Fact]
    public void Constructor_SafetyTimeoutBounds_MatchSanitizerConstants()
    {
        // 四点探针：把 controller 的 2–4h 行为边界与 ThermalPolicyConfigSanitizer 公开常量
        // 锁成同源——controller 私有常量向外漂移会让 Max+1tick 被接受，向内漂移会让 Min 被拒绝。
        var min = new EnergyDrvFanController(
            new FakeEnergyDrvTransport(),
            new FakeTimeProvider(),
            ThermalPolicyConfigSanitizer.MinForceMaxTimeout);
        Assert.Equal(ThermalPolicyConfigSanitizer.MinForceMaxTimeout, min.MaxCoolingSafetyTimeout);

        var max = new EnergyDrvFanController(
            new FakeEnergyDrvTransport(),
            new FakeTimeProvider(),
            ThermalPolicyConfigSanitizer.MaxForceMaxTimeout);
        Assert.Equal(ThermalPolicyConfigSanitizer.MaxForceMaxTimeout, max.MaxCoolingSafetyTimeout);

        Assert.Throws<ArgumentOutOfRangeException>(() => new EnergyDrvFanController(
            new FakeEnergyDrvTransport(),
            new FakeTimeProvider(),
            ThermalPolicyConfigSanitizer.MinForceMaxTimeout - TimeSpan.FromTicks(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new EnergyDrvFanController(
            new FakeEnergyDrvTransport(),
            new FakeTimeProvider(),
            ThermalPolicyConfigSanitizer.MaxForceMaxTimeout + TimeSpan.FromTicks(1)));
    }

    [Fact]
    public void RestoreDefault_WhenNormalWriteFails_RecordsLastWriteFailureWithoutThrowing()
    {
        var transport = new FakeEnergyDrvTransport { GetSucceeds = false, WriteMaxCoolingSucceeds = false };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        var exception = Record.Exception(controller.RestoreDefault);

        Assert.Null(exception);
        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
        Assert.NotNull(controller.LastWriteFailure);
        Assert.Contains("NORMAL", controller.LastWriteFailure);
    }

    [Fact]
    public void RestoreDefault_WhenDytcRestoreFails_RecordsLastWriteFailure()
    {
        var transport = new FakeEnergyDrvTransport
        {
            GetSucceeds = true,
            InitialMode = 0x0000BEEF,
            RestoreDytcSucceeds = false,
        };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        var exception = Record.Exception(controller.RestoreDefault);

        Assert.Null(exception);
        Assert.NotNull(controller.LastWriteFailure);
        Assert.Contains("DYTC", controller.LastWriteFailure);
        Assert.Equal(new[] { "get", "normal", "restore:0xBEEF" }, transport.Calls);
    }

    [Fact]
    public void SetLevel_MaxCooling_WhenWriteFails_ThrowsAndExposesFailure()
    {
        var transport = new FakeEnergyDrvTransport { WriteMaxCoolingSucceeds = false };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());

        Assert.Throws<Win32Exception>(() => controller.SetLevel(FanLevel.MaxCooling));

        Assert.NotEqual(FanLevel.MaxCooling, controller.CurrentLevel);
        Assert.NotNull(controller.LastWriteFailure);
    }

    [Fact]
    public void Tick_MaxCoolingRefresh_WhenWriteFails_ThrowsAndExposesFailure()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport();
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);
        transport.WriteMaxCoolingSucceeds = false;

        time.Now += TimeSpan.FromSeconds(8.950);

        Assert.Throws<Win32Exception>(controller.Tick);
        Assert.NotNull(controller.LastWriteFailure);
    }
}

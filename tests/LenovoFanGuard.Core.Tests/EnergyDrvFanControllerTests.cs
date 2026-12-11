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

        /// <summary>安全看门狗注册的定时器（实现经 <see cref="CreateTimer"/> 创建）。</summary>
        public FakeTimer? Timer { get; private set; }

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timer = new FakeTimer(callback, state, dueTime, period);
            return Timer;
        }
    }

    /// <summary>捕获回调的假定时器：<see cref="Fire"/> 模拟到点触发，<see cref="Due"/> 记录挂钟。</summary>
    private sealed class FakeTimer : ITimer
    {
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public FakeTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _callback = callback;
            _state = state;
            Due = dueTime;
            Period = period;
        }

        public TimeSpan Due { get; private set; }

        public TimeSpan Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime;
            Period = period;
            return true;
        }

        public void Fire() => _callback(_state);

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeEnergyDrvTransport : IEnergyDrvTransport
    {
        public List<string> Calls { get; } = new();

        public bool GetSucceeds { get; set; }

        public uint InitialMode { get; set; } = EnergyDrvProtocol.DytcPerformanceSetRequest;

        public bool WriteMaxCoolingSucceeds { get; set; } = true;

        public bool SetDytcSucceeds { get; set; } = true;

        public bool RestoreDytcSucceeds { get; set; } = true;

        /// <summary>写 NORMAL（WriteMaxCooling(false)）时抛异常（模拟设备拔出）。</summary>
        public bool ThrowOnWriteNormal { get; set; }

        /// <summary>RestoreDytcPerformance 时抛异常（模拟设备拔出）。</summary>
        public bool ThrowOnRestoreDytc { get; set; }

        public uint ReadMaxCoolingState()
        {
            Calls.Add("read");
            return EnergyDrvProtocol.MaxCoolingStateNormal;
        }

        public bool WriteMaxCooling(bool enabled)
        {
            if (ThrowOnWriteNormal && !enabled)
            {
                throw new InvalidOperationException("simulated device removal on normal write");
            }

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
            if (ThrowOnRestoreDytc)
            {
                throw new InvalidOperationException("simulated device removal on dytc restore");
            }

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
    public void Tick_AfterSafetyTimeout_WhenTransportThrows_DoesNotPropagateAndFlagsTimeout()
    {
        // 设备拔出（传输抛异常）时安全超时仍必须触发：不传播、MaxCoolingTimedOut=true，
        // 否则 App 永远看不到超时、ForceMax 异常重试卡死。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport
        {
            GetSucceeds = true,
            InitialMode = 0x0000BEEF,
            ThrowOnWriteNormal = true,
        };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += TimeSpan.FromHours(3);

        var exception = Record.Exception(controller.Tick);

        Assert.Null(exception);
        Assert.True(controller.MaxCoolingTimedOut);
    }

    [Fact]
    public void Tick_AfterSafetyTimeout_WhenNormalWriteFails_SecondTickWithinBackoff_WritesNothing()
    {
        // 生产传输失败返回 false（EnergyDrvTransport 全 catch 返 bool，设备拔出正是此路径）：
        // 回落未落到 EcAuto 时不得每拍（App 500ms）重跑 RestoreDefaultCore 无界重试写设备，
        // 对照成功路径「第二次 Tick 零写」的一次性兜底语义。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        time.Now += TimeSpan.FromHours(3);
        controller.Tick();
        var callsAfterTimeoutTick = transport.Calls.Count;

        time.Now += TimeSpan.FromMilliseconds(500);
        controller.Tick();

        Assert.Equal(callsAfterTimeoutTick, transport.Calls.Count);
    }

    [Fact]
    public void Tick_AfterSafetyTimeout_WhenNormalWriteFails_NoFastWriteInBackoffWindow()
    {
        // 退避窗口内整拍零写：尤其不得走续保分支重新置 FAST（24×7 红线）。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        time.Now += TimeSpan.FromHours(3);
        controller.Tick(); // 回落重试 #1（失败）

        time.Now += TimeSpan.FromSeconds(9); // 超过退避间隔：重试 #2（失败）
        controller.Tick();
        var callsAfterRetry = transport.Calls.Count;

        time.Now += TimeSpan.FromMilliseconds(500); // 退避窗口内
        controller.Tick();

        Assert.Equal(callsAfterRetry, transport.Calls.Count);
        Assert.DoesNotContain("fast", transport.Calls.Skip(callsAfterRetry));
    }

    [Fact]
    public void Tick_AfterSafetyTimeout_WhenNormalWriteFails_RetriesOnceAfterBackoffInterval()
    {
        // 退避到期后恰重试一次回落（best-effort 自愈，设备重插后可落 EcAuto），非每拍重试。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        time.Now += TimeSpan.FromHours(3);
        controller.Tick();
        var callsAfterTimeoutTick = transport.Calls.Count;

        time.Now += TimeSpan.FromSeconds(9);
        controller.Tick();

        Assert.Equal(callsAfterTimeoutTick + 2, transport.Calls.Count);
        Assert.Equal(new[] { "normal", "restore:0xBEEF" }, transport.Calls.Skip(callsAfterTimeoutTick));
    }

    [Fact]
    public void Tick_AfterSafetyTimeout_WhenNormalWriteFails_ExternalRestoreDefault_DoesNotResumeFastRefresh()
    {
        // App 超时错误路径（HandleSafetyTimeout catch）会调 public RestoreDefault()：
        // 续保守卫不得依赖 MaxCoolingTimedOut（它被 RestoreDefault 无条件清掉），
        // 否则设备恢复后下一拍落入续保分支重拉 FAST——安全超时后强冷复活（24×7 红线失守）。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        time.Now += TimeSpan.FromHours(3);
        controller.Tick(); // 到期：回落失败 → 退避 + 锁续保

        controller.RestoreDefault(); // 模拟 HandleSafetyTimeout 错误路径：清 MaxCoolingTimedOut
        Assert.False(controller.MaxCoolingTimedOut);

        transport.WriteMaxCoolingSucceeds = true; // 短暂故障后设备恢复
        var callsBefore = transport.Calls.Count;
        time.Now += TimeSpan.FromMilliseconds(500);

        var exception = Record.Exception(controller.Tick);

        Assert.Null(exception);
        Assert.Equal(callsBefore, transport.Calls.Count);
        Assert.DoesNotContain("fast", transport.Calls.Skip(callsBefore));
    }

    [Fact]
    public void Tick_AfterExpiredLatch_SetLevelMaxCooling_ReenablesRefresh()
    {
        // 闩锁仅 SetLevel 清除：用户重新授权强冷后续保必须恢复正常（不得永锁）。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        time.Now += TimeSpan.FromHours(3);
        controller.Tick(); // 回落失败 → 锁续保
        transport.WriteMaxCoolingSucceeds = true;

        controller.SetLevel(FanLevel.MaxCooling);
        time.Now += TimeSpan.FromSeconds(9);
        controller.Tick();

        Assert.Equal(new[] { "normal", "fast" }, transport.Calls.Skip(transport.Calls.Count - 2));
    }

    [Fact]
    public void RestoreDefault_WhenNormalWriteFails_SubsequentTickDoesNotWriteOrThrow()
    {
        // 非超时路径（遥测失效兜底等）外部 RestoreDefault 写失败：CurrentLevel 停 MaxCooling，
        // 但不得落入续保分支——写失败期 EnsureWrite 每拍抛异常刷气球，设备恢复后重拉 FAST
        // 更违背「离开强冷」兜底语义。必须锁住续保并退避重试回落。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        controller.RestoreDefault(); // 外部兜底：写失败，level 停 MaxCooling
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);

        var callsBefore = transport.Calls.Count;
        time.Now += TimeSpan.FromSeconds(9); // 退避到期：可重试回落，但不得走续保

        var exception = Record.Exception(controller.Tick);

        Assert.Null(exception); // 不得走 EnsureWrite 续保抛异常刷气球
        Assert.DoesNotContain("fast", transport.Calls.Skip(callsBefore)); // 不重拉 FAST

        // 短暂故障后设备恢复：退避窗口内零写，不重拉 FAST。
        transport.WriteMaxCoolingSucceeds = true;
        var callsAfterRetry = transport.Calls.Count;
        time.Now += TimeSpan.FromMilliseconds(500);
        Assert.Null(Record.Exception(controller.Tick));
        Assert.Equal(callsAfterRetry, transport.Calls.Count);
        Assert.DoesNotContain("fast", transport.Calls.Skip(callsAfterRetry));

        // 退避到期重试回落：设备已恢复则自愈落 EcAuto（best-effort）。
        time.Now += TimeSpan.FromSeconds(9);
        Assert.Null(Record.Exception(controller.Tick));
        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
    }

    [Fact]
    public void Tick_AfterSafetyTimeout_WhenTransportThrows_LocksRefreshAndRemainingStaysZero()
    {
        // 抛异常形态（自定义传输）与 false-return 形态同语义：回落失败锁住续保并退避重试；
        // 且 RemainingMaxCoolingTime 保持文档契约——已到期返回 TimeSpan.Zero，
        // 不得因退避把「已过安全时限」渲染成永远重来的倒计时。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport
        {
            GetSucceeds = true,
            InitialMode = 0x0000BEEF,
            ThrowOnWriteNormal = true,
        };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        time.Now += TimeSpan.FromHours(3);
        controller.Tick();

        Assert.True(controller.MaxCoolingTimedOut);
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);
        Assert.Equal(TimeSpan.Zero, controller.RemainingMaxCoolingTime);

        var callsBefore = transport.Calls.Count;
        time.Now += TimeSpan.FromMilliseconds(500);
        Assert.Null(Record.Exception(controller.Tick));
        Assert.Equal(callsBefore, transport.Calls.Count);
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
    public void RestoreDefault_WhenNormalWriteFails_KeepsPreviousLevelAndRecordsFailure()
    {
        // 部分失败与『以最近一次成功写入为准』一致：NORMAL 写失败时不得虚报 EcAuto，
        // CurrentLevel 保持先前档（此处为 MaxCooling）。
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        var exception = Record.Exception(controller.RestoreDefault);

        Assert.Null(exception);
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);
        Assert.NotNull(controller.LastWriteFailure);
        Assert.Contains("NORMAL", controller.LastWriteFailure);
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
    public void RestoreDefault_WhenNormalWriteThrows_DoesNotPropagate_KeepsPreviousLevel()
    {
        // 兜底契约锁死：传输抛异常也不得向调用方传播（设备拔出场景），
        // 失败记入 LastWriteFailure，档位保持先前档，安全超时标志被清。
        var transport = new FakeEnergyDrvTransport
        {
            GetSucceeds = true,
            InitialMode = 0x0000BEEF,
            ThrowOnWriteNormal = true,
        };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());
        controller.SetLevel(FanLevel.MaxCooling);

        var exception = Record.Exception(controller.RestoreDefault);

        Assert.Null(exception);
        Assert.NotNull(controller.LastWriteFailure);
        Assert.False(controller.MaxCoolingTimedOut);
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);
    }

    [Fact]
    public void RestoreDefault_WhenDytcRestoreThrows_NormalSucceeded_LevelIsEcAuto()
    {
        // NORMAL 成功后 DYTC 写回抛：不传播，且档位按最近一次成功写入置 EcAuto。
        var transport = new FakeEnergyDrvTransport
        {
            GetSucceeds = true,
            InitialMode = 0x0000BEEF,
            ThrowOnRestoreDytc = true,
        };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());
        controller.SetLevel(FanLevel.MaxCooling);

        var exception = Record.Exception(controller.RestoreDefault);

        Assert.Null(exception);
        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
        Assert.NotNull(controller.LastWriteFailure);
    }

    [Fact]
    public void RestoreDefault_CalledTwice_IsIdempotentAndNeverThrows()
    {
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, new FakeTimeProvider());
        controller.SetLevel(FanLevel.MaxCooling);

        Assert.Null(Record.Exception(controller.RestoreDefault));
        var levelAfterFirst = controller.CurrentLevel;

        Assert.Null(Record.Exception(controller.RestoreDefault));
        Assert.Equal(levelAfterFirst, controller.CurrentLevel);
        Assert.False(controller.MaxCoolingTimedOut);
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

    [Fact]
    public void MaxCoolingSafetyTimeout_IsOnIfanControllerContract()
    {
        // 集成扫描 #66：安全超时值提进接口（此前仅具体类有），调用方按接口可读。
        IFanController controller = new EnergyDrvFanController(
            new FakeEnergyDrvTransport { GetSucceeds = true },
            new FakeTimeProvider(),
            TimeSpan.FromHours(2));

        Assert.Equal(TimeSpan.FromHours(2), controller.MaxCoolingSafetyTimeout);
    }

    [Fact]
    public void SafetyWatchdog_AfterDeadlineWithoutTick_RestoresDefaultAndFlagsTimeout()
    {
        // 集成扫描 #66 核心锁：调用方 Tick 线程挂死时安全时限仍必须生效（独立看门狗兜底），
        // 否则限时纯靠 Tick 驱动 = fail-open，违背「防 24×7 死锁 100%」红线。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);
        transport.Calls.Clear();

        time.Now += TimeSpan.FromHours(3);
        time.Timer!.Fire(); // 不调用 controller.Tick()

        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
        Assert.True(controller.MaxCoolingTimedOut);
        Assert.Equal(new[] { "normal", "restore:0xBEEF" }, transport.Calls);
    }

    [Fact]
    public void SafetyWatchdog_BeforeDeadline_FireDoesNotWriteAndKeepsMaxCooling()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);
        transport.Calls.Clear();

        time.Now += TimeSpan.FromHours(1);
        time.Timer!.Fire();

        Assert.Empty(transport.Calls);
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);
        Assert.False(controller.MaxCoolingTimedOut);
    }

    [Fact]
    public void SafetyWatchdog_WhenRestoreFails_ReArmsRetryAndNeverPullsFast()
    {
        // 回落写失败仍不得重拉 FAST（24×7 红线），看门狗按退避重试且独立于调用方 Tick。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);
        transport.WriteMaxCoolingSucceeds = false;
        transport.Calls.Clear();

        time.Now += TimeSpan.FromHours(3);
        time.Timer!.Fire();

        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);
        Assert.True(controller.MaxCoolingTimedOut);
        Assert.DoesNotContain("fast", transport.Calls);
        Assert.Equal(1, transport.Calls.Count(c => c == "normal"));
        // 退避重试已重挂（非无限挂起）。
        Assert.NotEqual(Timeout.InfiniteTimeSpan, time.Timer.Due);
        Assert.True(time.Timer.Due > TimeSpan.Zero);
    }

    [Fact]
    public void SafetyWatchdog_WhenLeavingMaxCooling_Disarms()
    {
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        controller.SetLevel(FanLevel.EcAuto);

        Assert.Equal(Timeout.InfiniteTimeSpan, time.Timer!.Due);
    }

    [Fact]
    public void Dispose_StopsSafetyWatchdog_NoWritesAfterwards()
    {
        // 集成评审修-1：改安全超时走「重建控制器」时旧实例必须收掉挂钟（换实例前 Dispose），
        // 否则旧看门狗到点仍经共享传输写 NORMAL 与新控制器 8.95s 续保对打。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);
        controller.Dispose();
        transport.Calls.Clear();

        time.Now += TimeSpan.FromHours(3);
        time.Timer!.Fire();

        Assert.Empty(transport.Calls);
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);
    }

    [Fact]
    public void Dispose_Twice_IsIdempotentAndNeverThrows()
    {
        var controller = new EnergyDrvFanController(
            new FakeEnergyDrvTransport { GetSucceeds = true },
            new FakeTimeProvider());

        Assert.Null(Record.Exception(() =>
        {
            controller.Dispose();
            controller.Dispose();
        }));
    }

    [Fact]
    public void Tick_LatchSelfHealSucceeds_AfterDeadline_TimeoutFlagNotSwallowed()
    {
        // 评审必修（t14 OCR-3）：闩锁分支自愈成功（回落 EcAuto）经 RestoreDefaultCore 清掉
        // MaxCoolingTimedOut 后，到期超时标志必须重新置位——App 先 Tick 后读标志，
        // 吞掉即 UI 停留 ForceMax、硬件已 EcAuto、无提示（违背「锁不吞超时语义」与不虚报红线）。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        time.Now += TimeSpan.FromHours(3);
        controller.Tick(); // 到期回落失败 → 退避 + 闩锁，超时标志已置
        Assert.True(controller.MaxCoolingTimedOut);

        transport.WriteMaxCoolingSucceeds = true; // 设备恢复
        time.Now += TimeSpan.FromSeconds(9); // 退避到期
        controller.Tick(); // 闩锁分支自愈成功 → EcAuto

        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
        Assert.True(controller.MaxCoolingTimedOut); // 超时事件不得被自愈吞掉。
    }

    [Fact]
    public void SafetyWatchdog_LatchSelfHealSucceeds_AfterDeadline_TimeoutFlagNotSwallowed()
    {
        // 评审必修（t14 OCR-3）：看门狗闩锁分支同病，经 FakeTimer.Fire() 走 SafetyWatchdogTick。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);

        transport.WriteMaxCoolingSucceeds = false;
        time.Now += TimeSpan.FromHours(3);
        controller.Tick(); // 到期回落失败 → 退避 + 闩锁，超时标志已置
        Assert.True(controller.MaxCoolingTimedOut);

        transport.WriteMaxCoolingSucceeds = true; // 设备恢复
        time.Now += TimeSpan.FromSeconds(9); // 退避到期
        time.Timer!.Fire(); // 看门狗闩锁分支自愈 → EcAuto

        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel);
        Assert.True(controller.MaxCoolingTimedOut); // 超时事件不得被自愈吞掉。
    }

    // ===== 评审必修（t14 OCR 必修-1/-3）：已 Dispose 实例惰性 + 看门狗不与挂死 IO 抢锁 =====

    [Fact]
    public void Dispose_SetLevelTickRestoreDefault_AreInert_NoDeviceWrites_NoThrow()
    {
        // 必修-1：SetLevel/Tick/RestoreDefault 全程不查 _disposed 时，已 Dispose 实例仍写 FAST，
        // 且 ArmSafetyWatchdog 对已释放定时器抛 ObjectDisposedException（写 FAST 后才抛 →
        // 风扇停 100% 无安全超时）。修法：三者入口查 _disposed 整类惰性——零设备写入、不抛。
        // 不回归：非 Dispose 实例的全部既有行为（含 RestoreDefault 不抛且幂等）不变。
        var time = new FakeTimeProvider();
        var transport = new FakeEnergyDrvTransport { GetSucceeds = true, InitialMode = 0x0000BEEF };
        var controller = new EnergyDrvFanController(transport, time);
        controller.SetLevel(FanLevel.MaxCooling);
        controller.Dispose();
        transport.Calls.Clear();

        Assert.Null(Record.Exception(() => controller.SetLevel(FanLevel.MaxCooling)));
        Assert.Null(Record.Exception(controller.Tick));
        Assert.Null(Record.Exception(controller.RestoreDefault));

        Assert.Empty(transport.Calls); // 零设备写入：不写 FAST 也不写 NORMAL/DYTC。
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel); // 状态冻结不虚报。
    }

    /// <summary>FAST 写可挂死的传输：模拟设备 IO 挂死持锁场景（调用记录线程安全）。</summary>
    private sealed class BlockingFastWriteTransport : IEnergyDrvTransport
    {
        public readonly ManualResetEventSlim FastWriteEntered = new(false);
        public readonly ManualResetEventSlim ReleaseFastWrite = new(false);

        /// <summary>第 N 次 FAST 写挂死（1-based，默认 1 保持既有单-FAST 用例语义）。</summary>
        public int HangOnFastWriteNumber { get; set; } = 1;

        private readonly object _callGate = new();
        private readonly List<bool> _maxCoolingWrites = new();
        private int _fastWriteCount;

        public IReadOnlyList<bool> MaxCoolingWrites
        {
            get { lock (_callGate) return _maxCoolingWrites.ToArray(); }
        }

        public uint ReadMaxCoolingState() => EnergyDrvProtocol.MaxCoolingStateNormal;

        public bool WriteMaxCooling(bool enabled)
        {
            if (enabled)
            {
                // 仅真正挂死的第 N 次 FAST 写置位 FastWriteEntered（t14f 必修-1 堵缺口-2：
                // SetLevel 的 FAST#1 不挂不置位，避免竞态线程过早启动）。
                var count = Interlocked.Increment(ref _fastWriteCount);
                if (count == HangOnFastWriteNumber)
                {
                    FastWriteEntered.Set();
                    ReleaseFastWrite.Wait(TimeSpan.FromSeconds(30)); // IO 挂死直至测试放行。
                }
            }

            lock (_callGate)
            {
                _maxCoolingWrites.Add(enabled);
            }

            return true;
        }

        public uint QueryDytc() => EnergyDrvProtocol.DytcQueryResult;

        public bool TryGetDytcPerformance(out uint mode)
        {
            mode = EnergyDrvProtocol.DytcPerformanceSetRequest;
            return false;
        }

        public bool SetDytcPerformance(uint mode) => true;

        public bool RestoreDytcPerformance(uint? initialMode) => true;
    }

    [Fact]
    public void SafetyWatchdog_WhenSyncLockHeldByHungIo_StillFallsBackWithoutLock()
    {
        // 必修-3：_sync 跨阻塞设备 IO 全程持有时，SafetyWatchdogTick 抢不到锁就兜底回落失效，
        // 直接违背「Tick 线程挂死不得永久 100% 强冷」红线。修法：TryEnter 超时走无锁紧急回落
        // （只写 NORMAL 把风扇拉出 100%，不抛、重挂兜底）。
        // 不回归：锁空闲时看门狗仍走既有锁内同构路径（既有 SafetyWatchdog_* 用例不变）。
        var time = new FakeTimeProvider();
        var transport = new BlockingFastWriteTransport();
        var controller = new EnergyDrvFanController(transport, time);

        var setLevelTask = Task.Run(() => controller.SetLevel(FanLevel.MaxCooling));
        Assert.True(transport.FastWriteEntered.Wait(TimeSpan.FromSeconds(5))); // IO 已挂死且 _sync 被持有。

        time.Now += TimeSpan.FromHours(3);
        Assert.Null(Record.Exception(() => time.Timer!.Fire())); // 看门狗不得被锁死/不得抛。

        Assert.Contains(false, transport.MaxCoolingWrites); // 无锁紧急兜底写了 NORMAL。
        Assert.NotEqual(Timeout.InfiniteTimeSpan, time.Timer.Due); // 重挂兜底（防挂死写落地回 FAST）。

        transport.ReleaseFastWrite.Set(); // 放行挂死 IO，收尾。
        Assert.True(setLevelTask.Wait(TimeSpan.FromSeconds(5)));
        Assert.Null(Record.Exception(() => setLevelTask.GetAwaiter().GetResult()));
        controller.Dispose();
    }

    [Fact]
    public void SetLevel_MaxCooling_EmergencyFallbackDuringHungWrite_DoesNotRegrantFreshTimeout()
    {
        // 评审必修（t14 第二轮必修-3）：SetLevel(MaxCooling) 的 FAST 写挂死后落地，不得
        // 无条件覆盖无锁紧急回落的 NORMAL/闩锁/重挂、重新授予完整 3h 强冷（拆必修-3 红线）。
        // 修法：写期间观测到紧急回落（generation 变化）→ 走到期兜底同构路径
        // （RestoreDefaultCore + 超时置位），不授予新 3h。
        var time = new FakeTimeProvider();
        var transport = new BlockingFastWriteTransport();
        var controller = new EnergyDrvFanController(transport, time);

        var setLevelTask = Task.Run(() => controller.SetLevel(FanLevel.MaxCooling));
        Assert.True(transport.FastWriteEntered.Wait(TimeSpan.FromSeconds(5)));

        time.Now += TimeSpan.FromHours(3);
        Assert.Null(Record.Exception(() => time.Timer!.Fire())); // 紧急回落：NORMAL+闩锁+重挂。
        Assert.Contains(false, transport.MaxCoolingWrites);

        transport.ReleaseFastWrite.Set(); // 挂死 FAST 写落地。
        Assert.True(setLevelTask.Wait(TimeSpan.FromSeconds(5)));
        Assert.Null(Record.Exception(() => setLevelTask.GetAwaiter().GetResult()));

        Assert.Equal(FanLevel.EcAuto, controller.CurrentLevel); // 回落结果不得被覆盖。
        Assert.True(controller.MaxCoolingTimedOut); // 超时事件不得被吞。
        Assert.Null(controller.RemainingMaxCoolingTime); // 不得重新授予 3h 倒计时。
        Assert.False(transport.MaxCoolingWrites[^1]); // 挂死写落地后末位写必须是回落 NORMAL。
        Assert.Equal(Timeout.InfiniteTimeSpan, time.Timer!.Due); // 不得重挂 3h 挂钟。
        controller.Dispose();
    }

    // ===== 评审必修（t14 第三轮必修-2/-3）：挂死 IO 持锁时急停/关机/UI 读取不得被饿死 =====

    [Fact]
    public void RestoreDefault_WhenSyncLockHeldByHungIo_WritesNormalWithoutBlocking()
    {
        // 必修-2：急停钩子（CliCommands.SetEmergencyRestore(controller.RestoreDefault)）与关机
        // 路径（TrayApplicationContext 退出兜底）同场景——_sync 被挂死 IO 长持时 RestoreDefault
        // 的无界 lock(_sync) 会饿死 NORMAL 写：风扇留 FAST、进程退不出（拆「禁止任何形式的
        // 24×7 死锁 100% 强冷」红线）。修法：对齐看门狗模式——TryEnter 限时拿锁，超时代数式
        // 无锁写 NORMAL（挂死写落地后由 SetLevel 收尾观测回落）。
        // 不回归：RestoreDefault 不抛且幂等、闩锁语义、看门狗红线不变。
        var time = new FakeTimeProvider();
        var transport = new BlockingFastWriteTransport();
        var controller = new EnergyDrvFanController(transport, time);

        var setLevelTask = Task.Run(() => controller.SetLevel(FanLevel.MaxCooling));
        Assert.True(transport.FastWriteEntered.Wait(TimeSpan.FromSeconds(5))); // IO 已挂死且 _sync 被持有。

        var restoreTask = Task.Run(() => controller.RestoreDefault());
        Assert.True(restoreTask.Wait(TimeSpan.FromSeconds(5))); // 不得无限期阻塞。
        Assert.Null(Record.Exception(() => restoreTask.GetAwaiter().GetResult())); // 不抛。
        Assert.Contains(false, transport.MaxCoolingWrites); // 无锁 NORMAL 已写出。

        transport.ReleaseFastWrite.Set(); // 放行挂死写。
        Assert.True(setLevelTask.Wait(TimeSpan.FromSeconds(5)));
        // 代数守卫回归锁：挂死 FAST 写落地后不得覆盖回落结果，末位必须是回落 NORMAL。
        Assert.False(transport.MaxCoolingWrites[^1]);
        controller.Dispose();
    }

    [Fact]
    public void Dispose_WhenSyncLockHeldByHungIo_WritesNormalAndReturns()
    {
        // 必修-2（关机面）：Dispose 无界 lock(_sync) 会让进程退不出。同构修法：TryEnter 限时
        // + 超时代数式无锁写 NORMAL（退出兜底不留 FAST）后照常收挂钟。
        var time = new FakeTimeProvider();
        var transport = new BlockingFastWriteTransport();
        var controller = new EnergyDrvFanController(transport, time);

        var setLevelTask = Task.Run(() => controller.SetLevel(FanLevel.MaxCooling));
        Assert.True(transport.FastWriteEntered.Wait(TimeSpan.FromSeconds(5)));

        var disposeTask = Task.Run(() => controller.Dispose());
        Assert.True(disposeTask.Wait(TimeSpan.FromSeconds(5))); // 进程退出不得被锁卡死。
        Assert.Null(Record.Exception(() => disposeTask.GetAwaiter().GetResult()));
        Assert.Contains(false, transport.MaxCoolingWrites); // 退出兜底写 NORMAL。

        transport.ReleaseFastWrite.Set();
        Assert.True(setLevelTask.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void ReadOnlyProperties_WhenSyncLockHeldByHungIo_ReadWithoutBlocking()
    {
        // 必修-3：四个只读属性无界 lock(_sync)——挂死 IO 持锁时 UI 线程读 CurrentLevel/
        // LastWriteFailure/MaxCoolingTimedOut/RemainingMaxCoolingTime 全部卡死，B-1 仪表盘显示面
        // 失效。修法：锁外原子快照读（enum/bool/引用原子；_maxCoolingDeadline 改 long ticks+
        // Volatile.Read 防撕裂）。不回归：属性语义与 Remaining 契约（非强冷→null、到期→Zero）不变。
        var time = new FakeTimeProvider();
        var transport = new BlockingFastWriteTransport();
        var controller = new EnergyDrvFanController(transport, time);

        var setLevelTask = Task.Run(() => controller.SetLevel(FanLevel.MaxCooling));
        Assert.True(transport.FastWriteEntered.Wait(TimeSpan.FromSeconds(5)));

        var readTask = Task.Run(() =>
        {
            _ = controller.CurrentLevel;
            _ = controller.LastWriteFailure;
            _ = controller.MaxCoolingTimedOut;
            _ = controller.RemainingMaxCoolingTime;
        });
        Assert.True(readTask.Wait(TimeSpan.FromSeconds(5))); // 不得随 _sync 卡死。
        Assert.Null(Record.Exception(() => readTask.GetAwaiter().GetResult()));

        transport.ReleaseFastWrite.Set();
        Assert.True(setLevelTask.Wait(TimeSpan.FromSeconds(5)));
        controller.Dispose();
    }

    // ===== t14f 必修-1：TickCore 8.95s 续保双写补紧急代数守卫 =====

    [Fact]
    public void TickCore_RefreshDoubleWrite_EmergencyFallbackDuringHungFastWrite_DoesNotLeaveFastOnDisposeRace()
    {
        // t14f 必修-1：TickCore 8.95s 续保双写（NORMAL→FAST，:299-300）的 FAST 写挂死后落地，
        // 不得覆盖无锁紧急回落的 NORMAL——_currentLevel 卡 MaxCooling、Dispose 不再写 →
        // 进程退出风扇留 100%（正是代数守卫要守的 24×7/强冷限时红线）。
        // 修法：续保双写前后比对紧急回落代数（Volatile.Read(_emergencyGeneration)），
        // 不匹配→RestoreDefaultCore()+置 _maxCoolingTimedOut+跳过 _lastMaxRefresh（与 SetLevel :190-198 同款）。
        // 不回归：SetLevel 代数守卫（3ccd661）、限时拿锁/超时无锁写 NORMAL（9d74e50a）。
        var time = new FakeTimeProvider();
        var transport = new BlockingFastWriteTransport { HangOnFastWriteNumber = 2 };
        var controller = new EnergyDrvFanController(transport, time);

        controller.SetLevel(FanLevel.MaxCooling); // FAST#1 不挂（HangOnFastWriteNumber=2）。
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);

        time.Now += TimeSpan.FromSeconds(9); // 超过 8.95s 续保间隔。

        var tickTask = Task.Run(() => controller.Tick());
        Assert.True(transport.FastWriteEntered.Wait(TimeSpan.FromSeconds(5))); // 续保 FAST#2 挂死，持 _sync。

        var disposeTask = Task.Run(() => controller.Dispose());
        Assert.True(disposeTask.Wait(TimeSpan.FromSeconds(5))); // 250ms TryEnter 超时无锁路径，持锁期间完成。
        Assert.Null(Record.Exception(() => disposeTask.GetAwaiter().GetResult()));
        Assert.Contains(false, transport.MaxCoolingWrites); // 放行前：无锁紧急 NORMAL 已落地。

        transport.ReleaseFastWrite.Set(); // 放行挂死 FAST 写。
        Assert.True(tickTask.Wait(TimeSpan.FromSeconds(5)));

        Assert.False(transport.MaxCoolingWrites[^1]); // 守卫收尾写 NORMAL，末位不得是挂死 FAST。
        Assert.True(controller.MaxCoolingTimedOut); // 超时如实置位（与 SetLevel 守卫同款）。
        Assert.Null(controller.RemainingMaxCoolingTime); // 不得留强冷倒计时。
    }

    [Fact]
    public void TickCore_RefreshDoubleWrite_EmergencyFallbackDuringHungFastWrite_DoesNotLeaveFastOnRestoreDefaultRace()
    {
        // 同上，竞态方为 RestoreDefault（急停钩子/遥测失效兜底路径）：挂死续保 FAST 落地
        // 不得覆盖无锁回落的 NORMAL，守卫收尾写回 NORMAL 防退出留 100%。
        var time = new FakeTimeProvider();
        var transport = new BlockingFastWriteTransport { HangOnFastWriteNumber = 2 };
        var controller = new EnergyDrvFanController(transport, time);

        controller.SetLevel(FanLevel.MaxCooling);
        Assert.Equal(FanLevel.MaxCooling, controller.CurrentLevel);

        time.Now += TimeSpan.FromSeconds(9);

        var tickTask = Task.Run(() => controller.Tick());
        Assert.True(transport.FastWriteEntered.Wait(TimeSpan.FromSeconds(5)));

        var restoreTask = Task.Run(() => controller.RestoreDefault());
        Assert.True(restoreTask.Wait(TimeSpan.FromSeconds(5)));
        Assert.Null(Record.Exception(() => restoreTask.GetAwaiter().GetResult()));
        Assert.Contains(false, transport.MaxCoolingWrites); // 放行前：无锁 NORMAL 已落地。

        transport.ReleaseFastWrite.Set();
        Assert.True(tickTask.Wait(TimeSpan.FromSeconds(5)));

        Assert.False(transport.MaxCoolingWrites[^1]); // 末位必须是守卫回落 NORMAL。
        Assert.True(controller.MaxCoolingTimedOut);
        Assert.Null(controller.RemainingMaxCoolingTime);
    }
}

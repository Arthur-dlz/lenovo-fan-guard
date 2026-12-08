using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests.Control;

/// <summary>
/// ThermalPolicyEngine 契约：三级分级状态机（Auto 常驻 DYTC / ForceMax 锁死强冷 /
/// Normal 归还 EC），迟滞委托 AutoThermalPolicy，ForceMax 带安全超时且超时后
/// 禁止重开窗口（杜绝周期性重申构成 24×7 死锁）。纯逻辑，不碰硬件。
/// </summary>
public sealed class ThermalPolicyEngineTests
{
    private sealed class FakeTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 8, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static TelemetrySnapshot Snapshot(double? package = null, double? maxCore = null, double? usage = null)
        => new(package, maxCore, null, usage, false, TelemetrySource.LibreHardwareMonitor);

    private static TelemetrySnapshot Hot() => Snapshot(package: 80.0);

    private static TelemetrySnapshot Cold() => Snapshot(package: 55.0);

    [Fact]
    public void Constructor_DefaultsToAutoAndDytcPerformance()
    {
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), new FakeTimeProvider());

        Assert.Equal(ThermalMode.Auto, engine.Mode);
        Assert.Equal(FanLevel.DytcPerformance, engine.CurrentLevel);
        Assert.False(engine.ForceMaxTimedOut);
        Assert.False(engine.ForceMaxWindowClosed);
        Assert.Null(engine.RemainingForceMaxTime);
    }

    [Fact]
    public void Constructor_PersistedForceMax_StartsAuto()
    {
        var engine = new ThermalPolicyEngine(
            new ThermalPolicyConfig { Mode = ThermalMode.ForceMax },
            new FakeTimeProvider());

        Assert.Equal(ThermalMode.Auto, engine.Mode);
        Assert.Equal(FanLevel.DytcPerformance, engine.CurrentLevel);
        Assert.Null(engine.RemainingForceMaxTime);
    }

    [Fact]
    public void SetMode_ForceMax_StartsMaxCoolingAndWindow()
    {
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), new FakeTimeProvider());

        engine.SetMode(ThermalMode.ForceMax);

        Assert.Equal(ThermalMode.ForceMax, engine.Mode);
        Assert.Equal(FanLevel.MaxCooling, engine.CurrentLevel);
        Assert.Equal(TimeSpan.FromHours(3), engine.RemainingForceMaxTime);
        Assert.False(engine.ForceMaxTimedOut);
    }

    [Fact]
    public void SetMode_ForceMaxReasserted_DoesNotExtendWindow()
    {
        var time = new FakeTimeProvider();
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), time);
        engine.SetMode(ThermalMode.ForceMax);

        time.Now += TimeSpan.FromHours(1);
        engine.SetMode(ThermalMode.ForceMax);

        // 周期重申不重置 deadline：剩余仍是 2h，而不是重新从 3h 起算。
        Assert.Equal(TimeSpan.FromHours(2), engine.RemainingForceMaxTime);
    }

    [Fact]
    public void SetMode_ForceMax_ReenteredBeforeDeadline_DoesNotRestartWindow()
    {
        var time = new FakeTimeProvider();
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), time);
        engine.SetMode(ThermalMode.ForceMax);
        engine.SetMode(ThermalMode.Auto);

        // 退出 ForceMax 再进入也不得重开新窗口：deadline 自首次进入起固定。
        time.Now += TimeSpan.FromHours(2);
        engine.SetMode(ThermalMode.ForceMax);

        Assert.Equal(ThermalMode.ForceMax, engine.Mode);
        Assert.Equal(TimeSpan.FromHours(1), engine.RemainingForceMaxTime);
        Assert.False(engine.ForceMaxWindowClosed);
    }

    [Fact]
    public void SetMode_ForceMax_ReenteredAfterWindowExpired_IsRejected()
    {
        var time = new FakeTimeProvider();
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), time);
        engine.SetMode(ThermalMode.ForceMax);
        engine.SetMode(ThermalMode.Normal);

        // 原窗口已耗尽：退出再进同样拒绝，总强冷时长受一次 ForceMaxTimeout 约束。
        time.Now += TimeSpan.FromHours(3);
        Assert.Throws<InvalidOperationException>(() => { engine.SetMode(ThermalMode.ForceMax); });
        Assert.True(engine.ForceMaxWindowClosed);
        Assert.Equal(ThermalMode.Normal, engine.Mode);
    }

    [Fact]
    public void SetMode_Normal_ReturnsEcAuto()
    {
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), new FakeTimeProvider());

        engine.SetMode(ThermalMode.Normal);

        Assert.Equal(ThermalMode.Normal, engine.Mode);
        Assert.Equal(FanLevel.EcAuto, engine.CurrentLevel);
        Assert.Null(engine.RemainingForceMaxTime);
    }

    [Fact]
    public void Advance_Auto_HighTemperatureAtThreeSeconds_ReturnsMaxCooling()
    {
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), new FakeTimeProvider());

        Assert.Null(engine.Advance(Hot(), 2.9));
        Assert.Equal(FanLevel.MaxCooling, engine.Advance(Hot(), 0.1));
        Assert.Equal(FanLevel.MaxCooling, engine.CurrentLevel);
    }

    [Fact]
    public void Advance_Auto_LowTemperatureAtFiveSeconds_ReturnsDytcPerformance()
    {
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), new FakeTimeProvider());
        Assert.Equal(FanLevel.MaxCooling, engine.Advance(Hot(), 3.0));

        Assert.Null(engine.Advance(Cold(), 4.9));
        Assert.Equal(FanLevel.DytcPerformance, engine.Advance(Cold(), 0.1));
        Assert.Equal(FanLevel.DytcPerformance, engine.CurrentLevel);
    }

    [Fact]
    public void Advance_Auto_ThresholdOscillation_DoesNotFlap()
    {
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), new FakeTimeProvider());

        for (var i = 0; i < 10; i++)
        {
            Assert.Null(engine.Advance(Snapshot(package: 75.1), 1.0));
            Assert.Null(engine.Advance(Snapshot(package: 74.9), 1.0));
        }

        // 先切到强冷：低温迟滞只在强冷档才有回落入口（DYTC 档下低 dwell 不触发切换）。
        Assert.Equal(FanLevel.MaxCooling, engine.Advance(Hot(), 3.0));

        for (var i = 0; i < 10; i++)
        {
            Assert.Null(engine.Advance(Snapshot(package: 59.9), 1.0));
            Assert.Null(engine.Advance(Snapshot(package: 60.1), 1.0));
        }

        Assert.Equal(FanLevel.MaxCooling, engine.CurrentLevel);
    }

    [Fact]
    public void Advance_AfterForceMaxTimeout_AutoHighTemperatureStillTriggersMaxCooling()
    {
        var time = new FakeTimeProvider();
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), time);
        engine.SetMode(ThermalMode.ForceMax);

        time.Now += TimeSpan.FromHours(3);
        Assert.Equal(FanLevel.DytcPerformance, engine.Advance(Hot(), TimeSpan.FromHours(3).TotalSeconds));

        Assert.Equal(ThermalMode.Auto, engine.Mode);
        Assert.True(engine.ForceMaxTimedOut);
        Assert.Equal(FanLevel.DytcPerformance, engine.CurrentLevel);

        // 超时关窗只封锁手动 ForceMax；自动高温兜底仍然可用。
        Assert.Equal(FanLevel.MaxCooling, engine.Advance(Hot(), 3.0));
    }

    [Fact]
    public void ForceMax_AfterTimeout_CannotReopenWindow()
    {
        var time = new FakeTimeProvider();
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), time);
        engine.SetMode(ThermalMode.ForceMax);
        time.Now += TimeSpan.FromHours(3);
        engine.Advance(Hot(), TimeSpan.FromHours(3).TotalSeconds);

        Assert.True(engine.ForceMaxWindowClosed);
        Assert.Throws<InvalidOperationException>(() => { engine.SetMode(ThermalMode.ForceMax); });

        // 即使用户先切到 Normal/Auto，已关闭的窗口也不得重开。
        engine.SetMode(ThermalMode.Normal);
        Assert.Throws<InvalidOperationException>(() => { engine.SetMode(ThermalMode.ForceMax); });
        engine.SetMode(ThermalMode.Auto);
        Assert.Throws<InvalidOperationException>(() => { engine.SetMode(ThermalMode.ForceMax); });
    }

    [Fact]
    public void RemainingForceMaxTime_TracksConfiguredTimeout()
    {
        var time = new FakeTimeProvider();
        var engine = new ThermalPolicyEngine(new ThermalPolicyConfig(), time);

        Assert.Null(engine.RemainingForceMaxTime);

        engine.SetMode(ThermalMode.ForceMax);
        Assert.Equal(TimeSpan.FromHours(3), engine.RemainingForceMaxTime);

        time.Now += TimeSpan.FromHours(1);
        Assert.Equal(TimeSpan.FromHours(2), engine.RemainingForceMaxTime);
    }

    [Fact]
    public void SetMode_ForceMax_CustomTwoHourTimeout_TimesOutAtTwoHours()
    {
        var time = new FakeTimeProvider();
        var engine = new ThermalPolicyEngine(
            new ThermalPolicyConfig { ForceMaxTimeout = TimeSpan.FromHours(2) },
            time);
        engine.SetMode(ThermalMode.ForceMax);

        time.Now += TimeSpan.FromHours(2) - TimeSpan.FromSeconds(0.1);
        Assert.Null(engine.Advance(Hot(), 0.1));
        Assert.Equal(ThermalMode.ForceMax, engine.Mode);

        time.Now += TimeSpan.FromSeconds(0.1);
        Assert.Equal(FanLevel.DytcPerformance, engine.Advance(Hot(), 0.1));
        Assert.Equal(ThermalMode.Auto, engine.Mode);
        Assert.True(engine.ForceMaxTimedOut);
    }
}

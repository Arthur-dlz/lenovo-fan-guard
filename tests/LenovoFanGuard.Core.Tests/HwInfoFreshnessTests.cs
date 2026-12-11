using LenovoFanGuard.Core.Telemetry;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// HWiNFO 新鲜度判定：24h 未来容差（钳 0/拒收）、相对推进判据（停更检测）、
/// 语义锁（推进历史后短同值仍新鲜——字面『首轮基准不重置』必红）。
/// 注入时钟锁行为，不碰真实 HWiNFO。
/// </summary>
public sealed class HwInfoFreshnessTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private const long P0 = 1_800_000_000;

    // ===== 语义锁 A：推进历史后短同值仍新鲜 =====

    [Fact]
    public void IsFresh_AdvancingHistory_ThenShortSameValue_StaysFresh()
    {
        // 语义锁：t=0/30/60 三轮 PollTime 递进后 +61s/+62s 短同值仍新鲜。
        // 若重写成『首轮基准永不重置』：+61s 时 now-T0=61>60 → 误判停更 → 本用例必红。
        // 堵 HwInfoFreshness.cs 头注释警告的 1s 采样/2s 轮询误判病。
        var freshness = new HwInfoFreshness(TimeSpan.FromSeconds(60));

        // 推进历史：三轮 PollTime 递进
        Assert.True(freshness.IsFresh(true, P0, T0, out _));
        Assert.True(freshness.IsFresh(true, P0 + 30, T0.AddSeconds(30), out _));
        Assert.True(freshness.IsFresh(true, P0 + 60, T0.AddSeconds(60), out _));

        // 短同值：+61s/+62s 仍新鲜（龄期 31s/32s < 60s，推进基准在 +60s 而非 T0）
        Assert.True(freshness.IsFresh(true, P0 + 60, T0.AddSeconds(61), out _));
        Assert.True(freshness.IsFresh(true, P0 + 60, T0.AddSeconds(62), out _));
    }

    // ===== 真红 B：偏移 +8h 冻结在龄期钳 0 窗口内 +61s 判『停更』=====

    [Fact]
    public void IsFresh_FrozenPollTimeInFuture_ClampedAge_DetectsStaleAfterThreshold()
    {
        // 真红 B：poll=now+8h 冻结，+61s（龄期仍被钳 0 窗口内）即判 false 且 reason 含『停更』。
        // 当前负龄期一刀切 → 首轮即拒『龄期』→ 本用例红。重构后：龄期钳 0 + 相对推进判据捕获停更。
        var freshness = new HwInfoFreshness(TimeSpan.FromSeconds(60));
        var pollTime = P0 + 8 * 3600; // 超前 8h

        // 首轮：龄期 -8h → 钳 0 → 新鲜
        Assert.True(freshness.IsFresh(true, pollTime, T0, out _));

        // +61s：龄期 -8h+61s 仍在 [-24h,0) → 钳 0，但 PollTime 冻结 → 停更
        Assert.False(freshness.IsFresh(true, pollTime, T0.AddSeconds(61), out var reason));
        Assert.NotNull(reason);
        Assert.Contains("停更", reason);
    }

    // ===== 24h 未来容差 =====

    [Fact]
    public void IsFresh_FuturePollTimeWithinTolerance_ClampedToZero_StaysFresh()
    {
        // poll=now+8h（本地纪元秒场景）→ 24h 容差内钳 0 → 新鲜。
        // 当前负龄期一刀切拒收 → 红；重构后钳 0 → 绿。
        var freshness = new HwInfoFreshness(TimeSpan.FromSeconds(60));
        var pollTime = P0 + 8 * 3600;

        Assert.True(freshness.IsFresh(true, pollTime, T0, out _));
    }

    [Fact]
    public void IsFresh_FarFuturePollTime_Rejected()
    {
        // poll=now+25h 超 24h 容差 → 拒收『龄期不可信』。
        // 当前也拒（负龄期一刀切）→ 绿；重构后 <-24h 仍拒 → 持续绿（回归锁）。
        var freshness = new HwInfoFreshness(TimeSpan.FromSeconds(60));
        var pollTime = P0 + 25 * 3600;

        Assert.False(freshness.IsFresh(true, pollTime, T0, out var reason));
        Assert.NotNull(reason);
        Assert.Contains("龄期", reason);
    }

    // ===== 12h 停更端到端（卡片字面要求）=====

    [Fact]
    public void IsFresh_FrozenPollTimeInFuture_12Hours_EndToEnd()
    {
        // poll=now+8h 冻结 +12h → false 含『停更』（卡片字面端到端要求）。
        // 当前首轮即拒 → 红；重构后龄期 4h > 60s → 龄期超阈值判停更。
        var freshness = new HwInfoFreshness(TimeSpan.FromSeconds(60));
        var pollTime = P0 + 8 * 3600;

        Assert.True(freshness.IsFresh(true, pollTime, T0, out _));

        Assert.False(freshness.IsFresh(true, pollTime, T0.AddHours(12), out var reason));
        Assert.NotNull(reason);
        Assert.Contains("停更", reason);
    }

    // ===== 不回归锁：越域/正常龄期超阈值 =====

    [Fact]
    public void IsFresh_InvalidPollTime_Rejected()
    {
        var freshness = new HwInfoFreshness(TimeSpan.FromSeconds(60));

        Assert.False(freshness.IsFresh(false, P0, T0, out var reason));
        Assert.NotNull(reason);
        Assert.Contains("越域", reason);
    }

    [Fact]
    public void IsFresh_OldPollTime_DetectsStale()
    {
        var freshness = new HwInfoFreshness(TimeSpan.FromSeconds(60));

        Assert.True(freshness.IsFresh(true, P0, T0, out _));
        Assert.False(freshness.IsFresh(true, P0, T0.AddSeconds(120), out var reason));
        Assert.NotNull(reason);
        Assert.Contains("停更", reason);
    }
}

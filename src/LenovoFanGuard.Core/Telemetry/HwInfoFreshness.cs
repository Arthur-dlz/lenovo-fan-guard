using System.Diagnostics;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// HWiNFO 停更判定（纯逻辑 + 跨轮状态，停更阈值 60s 防冻结——冻结旧值严禁参与强冷触发）。
///
/// 语义取证（t14f 必修-2①，2026-12-12 调度席）：开源参考实现
/// Seraksab/Hwinfo.SharedMemory.Net（GitHub）明示 poll_time 为 Unix epoch UTC 秒
/// （与 DateTimeOffset.UtcNow.ToUnixTimeSeconds() 相减判陈旧，double 相减防垃圾值溢出）。
///
/// 定案语义（t14f 重写）：
/// ① 主判据 PollTime 龄期超阈值——age 用 double 计算防垃圾值溢出；
///    [-FutureSkewTolerance(24h), 0) 钳 0（本地纪元秒场景 UTC+8 每条超前 8h 不得拒收）；
///    &lt;-24h 拒『龄期不可信』（垃圾值/写入方时钟严重超前）。
/// ② 辅判据跨轮 PollTime 不推进持续超阈值——基准仅在 PollTime 推进（值≠上轮，首轮视为推进）时
///    重置 _lastPollTimeAdvanceAt=now；同值且 now-_lastPollTimeAdvanceAt&gt;staleAfter（严格&gt;）
///    判『停更（跨轮 PollTime 不推进）』。绝对年龄不可靠（未来钳 0）时靠相对推进量兜底检出停更。
/// ③ PollTime 越 0001–9999 合法域→不判新鲜直接 false（由 parser PollTimeValid 把关）。
///
/// 命中即判停更：调用方必须降级下一档，严禁把冻结旧值当新鲜温度参与强冷触发。
/// staleReason 含『停更』『越域』『龄期』关键词，异常经 Fail()→LastError+Trace 留痕。
/// </summary>
public sealed class HwInfoFreshness
{
    /// <summary>默认停更阈值（秒）：PollTime 龄期或跨轮不推进持续超过该值即判停更。</summary>
    public const int DefaultStaleAfterSeconds = 60;

    /// <summary>
    /// 未来时间容差（秒）：poll_time 超前时钟在此范围内钳 0 龄期（本地纪元秒/时钟微偏场景），
    /// 超出则拒『龄期不可信』。取 24h 量级——UTC+8 本地纪元秒超前 8h 必须宽容。
    /// </summary>
    private const double FutureSkewToleranceSeconds = 24 * 3600;

    private readonly TimeSpan _staleAfter;
    private readonly object _gate = new();

    private long? _lastPollTime;

    /// <summary>
    /// PollTime 最近一次推进（值变化或首轮）的时刻。仅在 PollTime 推进时重置——
    /// 同值时以本基准判『跨轮不推进』停更（相对推进量判据，龄期被钳 0 时的兜底）。
    /// </summary>
    private DateTimeOffset? _lastPollTimeAdvanceAt;

    public HwInfoFreshness()
        : this(TimeSpan.FromSeconds(DefaultStaleAfterSeconds))
    {
    }

    public HwInfoFreshness(TimeSpan staleAfter)
    {
        if (staleAfter <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(staleAfter), "停更阈值必须为正。");
        }

        _staleAfter = staleAfter;
    }

    /// <summary>
    /// 是否新鲜。返回 false 时 <paramref name="staleReason"/> 给出可诊断原因
    /// （含『停更』『越域』『龄期』关键词，供 UI/Trace 留痕）。
    /// </summary>
    public bool IsFresh(
        bool pollTimeValid,
        long pollTimeUnixSeconds,
        DateTimeOffset now,
        out string? staleReason)
    {
        lock (_gate)
        {
            if (!pollTimeValid)
            {
                staleReason = "PollTime 越域（非法/不可信）";
                Trace.WriteLine($"[LenovoFanGuard] HwInfoFreshness: {staleReason}");
                return false;
            }

            // double 相减防垃圾值溢出（参考 Seraksab/Hwinfo.SharedMemory.Net）。
            // 域内 PollTime 与当前 Unix 秒之差远小于 double 精度损失阈值，结果精确。
            var ageSeconds = (double)now.ToUnixTimeSeconds() - pollTimeUnixSeconds;

            // 未来容差 [-24h, 0)：钳 0（本地纪元秒/时钟微偏场景通路不得拒收）。
            // <-24h：垃圾值/写入方时钟严重超前 → 拒『龄期不可信』。
            if (ageSeconds < -FutureSkewToleranceSeconds)
            {
                staleReason = "PollTime 龄期不可信（超前超 24h 容差）";
                Trace.WriteLine($"[LenovoFanGuard] HwInfoFreshness: {staleReason}");
                return false;
            }

            if (ageSeconds < 0)
            {
                ageSeconds = 0;
            }

            // 主判据：龄期超阈值 → 停更。
            if (ageSeconds > _staleAfter.TotalSeconds)
            {
                staleReason = "HWiNFO 停更（PollTime 龄期超阈值）";
                Trace.WriteLine($"[LenovoFanGuard] HwInfoFreshness: {staleReason}");
                return false;
            }

            // 辅判据：跨轮 PollTime 不推进（相对推进量，龄期钳 0 时的兜底检出）。
            // 基准仅在 PollTime 推进（值≠上轮，首轮视为推进）时重置；
            // 同值且 now-_lastPollTimeAdvanceAt>staleAfter（严格>）判停更。
            // 原 :71 死分支（龄期检查先行使其不可达）已并入本判据，不留不可达状态。
            var advanced = _lastPollTime is not { } lastPoll || pollTimeUnixSeconds != lastPoll;
            if (advanced)
            {
                _lastPollTimeAdvanceAt = now;
            }
            else if (_lastPollTimeAdvanceAt is { } advanceAt && now - advanceAt > _staleAfter)
            {
                staleReason = "HWiNFO 停更（跨轮 PollTime 不推进）";
                Trace.WriteLine($"[LenovoFanGuard] HwInfoFreshness: {staleReason}");
                return false;
            }

            _lastPollTime = pollTimeUnixSeconds;
            staleReason = null;
            return true;
        }
    }
}

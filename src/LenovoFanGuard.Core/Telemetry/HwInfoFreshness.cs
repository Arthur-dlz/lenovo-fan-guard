namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// HWiNFO 停更判定（纯逻辑 + 跨轮状态，12h 停更防冻结）。定案语义（对抗审查确认）：
/// 主判据 PollTime（Unix 秒）相对时钟龄期超阈值；辅判据跨轮 PollTime 不推进且字节未变
/// 持续超阈值——字面单轮判定与 1s 采样/2s HWiNFO 轮询不相容，会把好源误判停更。
/// 命中即判停更：调用方必须降级下一档，严禁把冻结旧值当新鲜温度参与强冷触发。
/// PollTime 越 0001–9999 合法域/龄期不可信（负龄期、溢出）→ 不判新鲜直接 false。
/// </summary>
public sealed class HwInfoFreshness
{
    /// <summary>默认停更阈值（秒）：PollTime 龄期或跨轮不推进持续超过该值即判停更。</summary>
    public const int DefaultStaleAfterSeconds = 60;

    private readonly TimeSpan _staleAfter;
    private readonly object _gate = new();

    private long? _lastPollTime;
    private DateTimeOffset? _notAdvancingSince;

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
        bool bytesUnchangedSincePrevious,
        DateTimeOffset now,
        out string? staleReason)
    {
        lock (_gate)
        {
            if (!pollTimeValid)
            {
                staleReason = "PollTime 越域（非法/不可信）";
                return false;
            }

            // 域内 PollTime 与当前 Unix 秒之差远小于 long 上限（域宽约 3.2e11），减法无溢出。
            var ageSeconds = now.ToUnixTimeSeconds() - pollTimeUnixSeconds;

            // 负龄期（时钟回拨/写入方时钟超前）不可信，不判新鲜。
            if (ageSeconds < 0)
            {
                staleReason = "PollTime 龄期不可信（负龄期）";
                return false;
            }

            if (ageSeconds > (long)_staleAfter.TotalSeconds)
            {
                staleReason = "HWiNFO 停更（PollTime 龄期超阈值）";
                return false;
            }

            var notAdvancing = _lastPollTime is { } last
                               && pollTimeUnixSeconds == last
                               && bytesUnchangedSincePrevious;
            if (notAdvancing)
            {
                if (_notAdvancingSince is { } since)
                {
                    if (now - since > _staleAfter)
                    {
                        staleReason = "HWiNFO 停更（跨轮 PollTime 不推进且字节未变）";
                        return false;
                    }
                }
                else
                {
                    _notAdvancingSince = now;
                }
            }
            else
            {
                _notAdvancingSince = null;
            }

            _lastPollTime = pollTimeUnixSeconds;
            staleReason = null;
            return true;
        }
    }
}

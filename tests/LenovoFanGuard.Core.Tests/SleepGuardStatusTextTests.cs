using LenovoFanGuard.Core.Power;
using Xunit;

namespace LenovoFanGuard.Core.Tests;

/// <summary>
/// 挂机护航状态文案与风险判定契约（t16）：覆盖 (isActive, isBlackoutTemporary, configEnabled) 全部 8 种组合。
/// </summary>
public sealed class SleepGuardStatusTextTests
{
    [Theory]
    [InlineData(true, true, false, "纯黑护屏临时持旗生效中（关闭护屏后释放）", false)]
    [InlineData(true, true, true, "纯黑护屏临时持旗生效中（关闭护屏后释放）", false)]
    [InlineData(true, false, true, "已开启：持有 ES_DISPLAY_REQUIRED，阻断息屏进入 S0 现代待机", false)]
    [InlineData(true, false, false, "已开启：持有 ES_DISPLAY_REQUIRED，阻断息屏进入 S0 现代待机", false)]
    [InlineData(false, false, true, "配置已开启，但当前未生效", true)]
    [InlineData(false, true, true, "配置已开启，但当前未生效", true)]
    [InlineData(false, false, false, "未开启（风险：自然息屏可能进入 S0 现代待机并压制风扇调度）", true)]
    [InlineData(false, true, false, "未开启（风险：自然息屏可能进入 S0 现代待机并压制风扇调度）", true)]
    public void Format_And_IsWarning_CoverAllEightBooleanCombinations(
        bool isActive,
        bool isBlackoutTemporary,
        bool configEnabled,
        string expectedText,
        bool expectedWarning)
    {
        var text = SleepGuardStatusText.Format(
            isActive: isActive,
            isBlackoutTemporary: isBlackoutTemporary,
            configEnabled: configEnabled);

        Assert.Equal(expectedText, text);
        Assert.Equal(expectedWarning, SleepGuardStatusText.IsWarning(isActive));
    }
}

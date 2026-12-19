namespace LenovoFanGuard.Core.Power;

/// <summary>
/// 后台挂机护航状态文案与风险判定（纯静态，零 UI/Win32 依赖）：
/// 如实区分护屏临时持旗、常驻护航、配置开启但未生效与未开启（S0 现代待机风险）。
/// </summary>
public static class SleepGuardStatusText
{
    public static string Format(bool isActive, bool isBlackoutTemporary, bool configEnabled)
    {
        if (isActive)
        {
            return isBlackoutTemporary
                ? "纯黑护屏临时持旗生效中（关闭护屏后释放）"
                : "已开启：持有 ES_DISPLAY_REQUIRED，阻断息屏进入 S0 现代待机";
        }

        return configEnabled
            ? "配置已开启，但当前未生效"
            : "未开启（风险：自然息屏可能进入 S0 现代待机并压制风扇调度）";
    }

    /// <summary>未处于有效护航状态时视为风险提示状态，供界面着色。</summary>
    public static bool IsWarning(bool isActive) => !isActive;
}

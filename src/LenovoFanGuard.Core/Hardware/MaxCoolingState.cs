namespace LenovoFanGuard.Core.Hardware;

/// <summary>
/// 强冷（除尘）状态解码结果：<see cref="Unknown"/> 表示写入后 EC 翻转尚未完成或读值不可识别，
/// 调用方应容忍约 100–200ms 翻转延迟（见 <c>docs/HARDWARE-PROTOCOL.md</c> §1）。
/// 枚举数值不是协议值，协议原始值到本枚举的映射见
/// <see cref="EnergyDrvProtocol.DecodeMaxCoolingState"/>。
/// </summary>
public enum MaxCoolingState
{
    /// <summary>无法识别的读值或翻转尚未完成。</summary>
    Unknown = 0,

    /// <summary>NORMAL（EC 自主控制，读值 133）。</summary>
    Normal = 1,

    /// <summary>FAST（强冷满转，读值 3）。</summary>
    Fast = 2,
}

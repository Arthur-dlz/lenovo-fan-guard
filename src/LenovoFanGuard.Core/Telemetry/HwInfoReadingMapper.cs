using System.Text;

namespace LenovoFanGuard.Core.Telemetry;

/// <summary>
/// HWiNFO 读数 → 统一快照语义映射（纯函数）。标签取 LabelUser（非空）否则 LabelOrig；
/// 只映射 CPU 传感器名下的读数（HWiNFO 返回全传感器，LHM 路径靠 HardwareType.Cpu 过滤——
/// 非 CPU「…Package」经 ??= 先到先得会锁低温漏触发，GPU「Core/Package Power/Throttling」
/// 确定性污染对应字段）；对应传感器缺失的字段留 null（UI 显示 n/a），禁止瞎映射；
/// NaN/±∞ 与 <see cref="TelemetrySnapshot.EffectiveTemperatureCelsius"/> 同口径过滤；
/// 四项（Package 温度/MaxCore/功耗/占用）全 miss 返回 null——对齐 LHM
/// 「全未映射→不出全 null 快照」契约，让降级链路继续往下走。
/// </summary>
public static class HwInfoReadingMapper
{
    /// <summary>语义映射；无可映射读数返回 null。</summary>
    public static TelemetrySnapshot? TryMap(
        IReadOnlyList<HwInfoSensorElement> sensors,
        IReadOnlyList<HwInfoReadingElement> readings,
        TelemetrySource source)
    {
        ArgumentNullException.ThrowIfNull(sensors);
        ArgumentNullException.ThrowIfNull(readings);

        double? packageTemperature = null;
        double? coreMaxSensor = null;
        double? perCoreMax = null;
        double? packagePower = null;
        double? cpuTotalLoad = null;
        var throttling = false;

        foreach (var reading in readings)
        {
            // NaN/±∞ 首读数不得既入库又挡掉后续有效读数（与 LHM provider continue 同口径）。
            if (!double.IsFinite(reading.Value))
            {
                continue;
            }

            if (!IsCpuSensor(sensors, reading.SensorIndex))
            {
                continue;
            }

            var label = EffectiveLabel(reading);
            switch (reading.Type)
            {
                case HwInfoReadingType.Temp:
                    // 评审必修（t14）：Unit 必须校验/换算——华氏度按摄氏度入库会让 Auto 策略
                    // 恒判高温强冷；未知非空单位拒收禁瞎入库（字段留 null 走降级）。
                    if (!TryNormalizeTemperatureCelsius(reading, out var celsius))
                    {
                        break;
                    }

                    if (ContainsLabel(label, "Package") || ContainsLabel(label, "封装"))
                    {
                        packageTemperature ??= celsius;
                    }
                    else if (ContainsLabel(label, "Core Max"))
                    {
                        coreMaxSensor ??= celsius;
                    }
                    else if (ContainsLabel(label, "Core")
                             && !ContainsLabel(label, "Distance")
                             && !ContainsLabel(label, "Average")
                             && (perCoreMax is null || celsius > perCoreMax.Value))
                    {
                        perCoreMax = celsius;
                    }

                    break;

                case HwInfoReadingType.Power:
                    if (ContainsLabel(label, "Package"))
                    {
                        packagePower ??= reading.Value;
                    }

                    break;

                case HwInfoReadingType.Usage:
                    if (ContainsLabel(label, "Total") || ContainsLabel(label, "总"))
                    {
                        cpuTotalLoad ??= reading.Value;
                    }

                    break;
            }

            // Throttling/HTC 类读数（任意 Type）仅在值 > 0 时置真（与 LHM provider 同口径）。
            if (reading.Value > 0
                && (ContainsLabel(label, "Throttling") || ContainsLabel(label, "HTC")))
            {
                throttling = true;
            }
        }

        if (packageTemperature is null && coreMaxSensor is null && perCoreMax is null
            && packagePower is null && cpuTotalLoad is null)
        {
            return null;
        }

        // Core Max 传感器优先，各 Core 温度取最大为回退（与 LibreHardwareTelemetryProvider 同口径）。
        var maxCoreTemperature = coreMaxSensor ?? perCoreMax;
        return new TelemetrySnapshot(
            packageTemperature,
            maxCoreTemperature,
            packagePower,
            cpuTotalLoad,
            throttling,
            source);
    }

    /// <summary>LabelUser（NUL 截断后）非空否则 LabelOrig。</summary>
    private static string EffectiveLabel(HwInfoReadingElement reading)
        => reading.LabelUser.Length > 0 ? reading.LabelUser : reading.LabelOrig;

    /// <summary>
    /// 温度单位归一（评审必修）：空单位/摄氏标记按 °C 原值；华氏标记换算 (F-32)×5/9；
    /// 其余非空单位拒收（返回 false，禁瞎入库）。功耗/占用单位不在本修法范围（评审点即温度）。
    /// </summary>
    private static bool TryNormalizeTemperatureCelsius(HwInfoReadingElement reading, out double celsius)
    {
        var unit = reading.Unit.Trim();
        if (unit.Length == 0 || IsCelsiusUnit(unit))
        {
            celsius = reading.Value;
            return true;
        }

        if (IsFahrenheitUnit(unit))
        {
            celsius = (reading.Value - 32) * 5.0 / 9.0;
            return double.IsFinite(celsius); // 换算结果非有限同样拒收。
        }

        celsius = 0;
        return false;
    }

    /// <summary>摄氏标记：全形 ℃/°C 先行精确匹配；其余剥掉非 ASCII 字母（°/解码残留）后比词根。</summary>
    private static bool IsCelsiusUnit(string unit)
        => unit.Equals("°C", StringComparison.OrdinalIgnoreCase)
           || unit.Equals("℃", StringComparison.Ordinal)
           || NormalizeUnitLetters(unit) is "C" or "DEGC" or "CELSIUS";

    /// <summary>华氏标记：全形 ℉/°F 先行精确匹配；其余剥掉非 ASCII 字母（°/解码残留）后比词根。</summary>
    private static bool IsFahrenheitUnit(string unit)
        => unit.Equals("°F", StringComparison.OrdinalIgnoreCase)
           || unit.Equals("℉", StringComparison.Ordinal)
           || NormalizeUnitLetters(unit) is "F" or "DEGF" or "FAHRENHEIT";

    /// <summary>只保留 ASCII 字母并大写：兼容 °/℃ 外的 UTF-8/GBK 解码残留形态（如 Â°C → C）。</summary>
    private static string NormalizeUnitLetters(string unit)
        => new(unit.ToUpperInvariant().Where(char.IsAsciiLetter).ToArray());

    /// <summary>
    /// CPU 传感器过滤：按传感器名（NameUser 非空否则 NameOrig）含 CPU 判定；
    /// SensorIndex 越界（损坏数据）保守丢弃——宁可漏读走降级兜底，不得错读污染触发输入。
    /// </summary>
    private static bool IsCpuSensor(IReadOnlyList<HwInfoSensorElement> sensors, uint sensorIndex)
    {
        if (sensorIndex >= (uint)sensors.Count)
        {
            return false;
        }

        var sensor = sensors[(int)sensorIndex];
        var name = sensor.NameUser.Length > 0 ? sensor.NameUser : sensor.NameOrig;
        return ContainsLabel(name, "CPU");
    }

    /// <summary>
    /// 标签包含判定（OrdinalIgnoreCase）。标签经解析器 Latin1 无损解码，HWiNFO 写中文标签时
    /// 调用方拿到的是 UTF-8/GBK 解码残留——对非 ASCII 词根同时匹配 UTF-8/GBK 残留形态，
    /// 保证换机型/汉化皮肤下映射不哑火。
    /// </summary>
    private static bool ContainsLabel(string label, string token)
    {
        if (label.Contains(token, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        foreach (var form in ResidualForms(token))
        {
            if (label.Contains(form, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>非 ASCII 词根的解码残留形态：UTF-8 字节经 Latin1 解码 / GBK 字节经 Latin1 解码。</summary>
    private static IEnumerable<string> ResidualForms(string token)
    {
        if (token.All(c => c <= 0x7F))
        {
            yield break;
        }

        yield return Encoding.Latin1.GetString(Encoding.UTF8.GetBytes(token));

        if (GbkBytes.TryGetValue(token, out var gbk))
        {
            yield return Encoding.Latin1.GetString(gbk);
        }
    }

    /// <summary>
    /// GB2312/GBK 编码字节（CP936 实测定值：封装=B7E2 D7B0、总=D7DC，禁止拍脑袋写码位；
    /// 引入 CodePages NuGet 可换运行时编码表，本轮禁依赖故硬编码）。
    /// </summary>
    private static readonly IReadOnlyDictionary<string, byte[]> GbkBytes =
        new Dictionary<string, byte[]>
        {
            ["封装"] = new byte[] { 0xB7, 0xE2, 0xD7, 0xB0 },
            ["总"] = new byte[] { 0xD7, 0xDC },
        };
}

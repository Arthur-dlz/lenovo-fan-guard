using System.ComponentModel;
using System.IO;
using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Power;
using LenovoFanGuard.Core.Telemetry;

namespace LenovoFanGuard.Cli;

/// <summary>
/// 实机验证工具命令集：遥测、三级档位、强冷/DYTC 续保、EC 翻转与挂机护航。
/// 所有写档命令 try/finally 兜底 RestoreDefault，命令时长均设上限防止 24×7 死锁 100%。
/// 写档期间同时挂接进程级急停（Ctrl+C / 进程退出），避免中断后遗留 FAST 或 DYTC 档位。
/// 退出码：0 成功 / 2 用法错误 / 3 notCovered（设备缺失、无权限、Win32 失败，或急停中断）/ 1 意外。
/// </summary>
internal static class CliCommands
{
    private const int UsageExitCode = 2;
    private const int NotCoveredExitCode = 3;

    private static Action? _emergencyRestore;

    /// <summary>急停触发信号：CancelKeyPress 设 e.Cancel=true 后进程不终止，
    /// 写档循环必须检查本标志自行退出，否则急停写完 NORMAL 命令仍继续跑（证据污染）。</summary>
    private static volatile bool _emergencyTriggered;

    /// <summary>
    /// 注册进程级急停动作（由 Program.cs 的 CancelKeyPress/ProcessExit 触发）。
    /// 动作只做 best-effort 回写，失败不回抛——中断现场不追加异常。
    /// </summary>
    internal static void SetEmergencyRestore(Action restore)
    {
        _emergencyTriggered = false;
        _emergencyRestore = restore;
    }

    internal static void ClearEmergencyRestore()
    {
        _emergencyRestore = null;
        _emergencyTriggered = false;
    }

    /// <summary>急停是否已触发（写档循环据此提前退出，避免读数被钩子写入污染）。</summary>
    internal static bool EmergencyTriggered => _emergencyTriggered;

    /// <summary>
    /// 写档是否在飞（钩子已注册或急停已触发）。Ctrl+C 处理器据此分流：
    /// 只读命令放行走默认终止（不再永久拦截逼关终端），写档命令才 e.Cancel=true
    /// 做一次性急停回写。
    /// </summary>
    internal static bool IsWriteCommandInFlight
        => Volatile.Read(ref _emergencyRestore) is not null || _emergencyTriggered;

    /// <summary>
    /// 执行并取走急停动作（只跑一次：Ctrl+C 与 ProcessExit 可能连续触发）。
    /// 触发后置 <see cref="_emergencyTriggered"/>，写档循环据此退出。
    /// </summary>
    internal static void RunEmergencyRestore()
    {
        _emergencyTriggered = true;
        var restore = Interlocked.Exchange(ref _emergencyRestore, null);
        if (restore is null)
        {
            return;
        }

        try
        {
            restore();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"emergency-restore 失败（现场已被中断，不再重试）：{ex.Message}");
        }
    }

    public static int Run(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        var command = args[0].ToLowerInvariant();
        Dictionary<string, string?> options;
        try
        {
            options = ParseOptions(args.Skip(1).ToArray());
        }
        catch (FormatException ex)
        {
            Console.Error.WriteLine(ex.Message);
            PrintUsage();
            return UsageExitCode;
        }

        return command switch
        {
            "telemetry" => RunTelemetry(options),
            "levels" => RunLevels(options),
            "max" => RunMax(options),
            "dytc" => RunDytc(options),
            "dytc-query" => RunDytcQuery(),
            "dytc-get" => RunDytcGet(),
            "dytc-set" => RunDytcSet(),
            "maxcool-read" => RunMaxCoolingRead(),
            "flip" => RunFlip(),
            "sleepguard" => RunSleepGuard(options),
            _ => Unknown(command),
        };
    }

    private static int RunTelemetry(Dictionary<string, string?> options)
    {
        if (!TryGetBoundedInt(options, "samples", 1, 1, 60, out var samples))
        {
            return UsageExitCode;
        }

        return Execute(() =>
        {
            using var lhm = new LibreHardwareTelemetryProvider();
            using var hwinfo = new HwInfoTelemetryProvider();
            // 三级降级链（与 TrayApplicationContext 同构）：LHM → HWiNFO 共享内存 → SystemTimes 兜底。
            var provider = new CpuUsageEnrichingProvider(new FallbackTelemetryProvider(
                lhm,
                new FallbackTelemetryProvider(hwinfo, new SystemTimesTelemetryProvider())));
            var anySuccess = false;
            var anyTemperature = false;

            for (var i = 0; i < samples; i++)
            {
                if (i > 0)
                {
                    Thread.Sleep(1000);
                }

                if (provider.TryRead(out var snapshot))
                {
                    anySuccess = true;
                    if (snapshot.EffectiveTemperatureCelsius is not null)
                    {
                        anyTemperature = true;
                    }

                    Console.WriteLine(
                        $"source={snapshot.Source} packageTemp={Format(snapshot.CpuPackageTemperatureCelsius)} " +
                        $"coreMax={Format(snapshot.MaxCoreTemperatureCelsius)} power={Format(snapshot.PackagePowerWatts)} " +
                        $"usage={Format(snapshot.CpuUsagePercent)} throttling={snapshot.IsThermalThrottling}");
                }
                else
                {
                    Console.WriteLine("source=unavailable notCovered（首读为采样基线或传感器不可用）");
                }
            }

            if (!anySuccess || !anyTemperature)
            {
                var diagnostic = FormatTelemetryDiagnosticLine(lhm.DiagnosticState, lhm.LastError);
                if (diagnostic is not null)
                {
                    Console.WriteLine(diagnostic);
                }
            }

            return anySuccess ? 0 : NotCoveredExitCode;
        });
    }

    internal static string? FormatTelemetryDiagnosticLine(ProbeDiagnosticState state, string? lastError)
    {
        if (state == ProbeDiagnosticState.Ok)
        {
            return null;
        }

        var guidance = TelemetryStatusText.FormatProbeGuidance(state, probeError: null);
        var line = $"diagnostic={state}";
        if (!string.IsNullOrEmpty(guidance))
        {
            line += $" guidance=\"{guidance}\"";
        }

        if (!string.IsNullOrWhiteSpace(lastError))
        {
            line += $" lastError={lastError.ReplaceLineEndings(" ")}";
        }

        return line;
    }

    private static int RunLevels(Dictionary<string, string?> options)
    {
        if (!TryGetBoundedInt(options, "hold-seconds", 2, 1, 60, out var holdSeconds))
        {
            return UsageExitCode;
        }

        return Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            var controller = new EnergyDrvFanController(transport);
            SetEmergencyRestore(controller.RestoreDefault);
            var interrupted = false;
            try
            {
                var sequence = new[]
                {
                    FanLevel.EcAuto, FanLevel.DytcPerformance, FanLevel.MaxCooling, FanLevel.EcAuto,
                };
                foreach (var level in sequence)
                {
                    // t13 必修-6：急停回写 NORMAL 后不得继续 sequence 下一项（防中断后重拉 FAST）。
                    if (EmergencyTriggered)
                    {
                        break;
                    }

                    controller.SetLevel(level);
                    Console.WriteLine($"set={level} current={controller.CurrentLevel}");
                    TickFor(controller, TimeSpan.FromSeconds(holdSeconds));
                }
            }
            finally
            {
                controller.RestoreDefault();
                // t13 必修-6：清标志前捕获中断状态（ClearEmergencyRestore 会清标志，尾部再读恒 0）。
                interrupted = EmergencyTriggered;
                ClearEmergencyRestore();
            }

            return interrupted ? NotCoveredExitCode : 0;
        });
    }

    private static int RunMax(Dictionary<string, string?> options)
    {
        if (!TryGetBoundedInt(options, "seconds", 15, 1, 300, out var seconds))
        {
            return UsageExitCode;
        }

        return Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            var controller = new EnergyDrvFanController(transport);
            SetEmergencyRestore(controller.RestoreDefault);
            var interrupted = false;
            try
            {
                // t13 必修-3：注册钩子→首写微窗口内急停后不得再拉 FAST 档。
                if (EmergencyTriggered)
                {
                    return NotCoveredExitCode;
                }

                controller.SetLevel(FanLevel.MaxCooling);
                Console.WriteLine(
                    $"set=MaxCooling safetyTimeout={controller.MaxCoolingSafetyTimeout} " +
                    $"（CLI 上限 {seconds}s，防止 24×7 死锁 100%）");

                var end = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
                var nextRead = DateTime.UtcNow;
                while (DateTime.UtcNow < end && !EmergencyTriggered)
                {
                    controller.Tick();
                    if (DateTime.UtcNow >= nextRead)
                    {
                        Console.WriteLine($"state={transport.ReadMaxCoolingState()} (133=NORMAL, 3=FAST)");
                        nextRead = DateTime.UtcNow.AddSeconds(1);
                    }

                    Thread.Sleep(500);
                }

                if (EmergencyTriggered)
                {
                    // 急停已写 NORMAL：不再做「固件自动回落」观察——读数会被钩子写入污染，
                    // 不能宣称回落已验证（README 约束）。
                    Console.WriteLine(
                        "emergency-triggered: 急停已回写 NORMAL，跳过固件回落观察；" +
                        "回落结果 notCovered（钩子写入与固件回落不可分）");
                    return NotCoveredExitCode;
                }

                // 观察期保留急停钩子：正常完成时钩子不触发，读数不受污染；一旦 Ctrl+C/ProcessExit
                // 触发，急停写 NORMAL 并置 EmergencyTriggered——观察循环必须同样检查，
                // 否则钩子写入被读成「固件自动回落」（假验证）。
                Console.WriteLine("续保已停止，轮询等待固件自动回落 NORMAL(133)，上限 30s…");
                var fallbackStart = DateTime.UtcNow;
                var state = transport.ReadMaxCoolingState();
                while (state != EnergyDrvProtocol.MaxCoolingStateNormal
                       && DateTime.UtcNow - fallbackStart < TimeSpan.FromSeconds(30)
                       && !EmergencyTriggered)
                {
                    Thread.Sleep(500);
                    state = transport.ReadMaxCoolingState();
                }

                if (EmergencyTriggered)
                {
                    Console.WriteLine(
                        "emergency-triggered: 急停在固件回落观察期内触发，读数被钩子写入污染；" +
                        "回落结果 notCovered（钩子写入与固件回落不可分）");
                    return NotCoveredExitCode;
                }

                var fallbackElapsed = DateTime.UtcNow - fallbackStart;
                if (state == EnergyDrvProtocol.MaxCoolingStateNormal)
                {
                    Console.WriteLine(
                        $"stateAfterStop={state} (NORMAL) fallback={fallbackElapsed.TotalSeconds:0.0}s");
                }
                else
                {
                    // 回落未验证不能静默成功：按 notCovered 退出（先例见 RunTelemetry）。
                    // CLI 随后在 finally 兜底写回 NORMAL，之后的 maxcool-read 不再反映固件回落结果。
                    Console.WriteLine(
                        $"stateAfterStop={state} fallback=timeout(30s) elapsed={fallbackElapsed.TotalSeconds:0.0}s " +
                        "notCovered: 30s 内未观察到固件自动回落；" +
                        "CLI 随后兜底写回 NORMAL，之后读取不再反映固件回落结果");
                    return NotCoveredExitCode;
                }
            }
            finally
            {
                controller.RestoreDefault();
                // t13 必修-3：清标志前捕获中断状态（清标志后尾部再读恒 0）。
                interrupted = EmergencyTriggered;
                ClearEmergencyRestore();
            }

            return interrupted ? NotCoveredExitCode : 0;
        });
    }

    private static int RunDytc(Dictionary<string, string?> options)
    {
        if (!TryGetBoundedInt(options, "seconds", 35, 1, 300, out var seconds))
        {
            return UsageExitCode;
        }

        return Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            var controller = new EnergyDrvFanController(transport);
            SetEmergencyRestore(controller.RestoreDefault);
            var interrupted = false;
            try
            {
                // t13 必修-6：注册钩子→首写微窗口内急停后不得再拉 DYTC 档。
                if (EmergencyTriggered)
                {
                    return NotCoveredExitCode;
                }

                controller.SetLevel(FanLevel.DytcPerformance);
                Console.WriteLine($"set=DytcPerformance mode=0x{EnergyDrvProtocol.DytcPerformanceSetRequest:X}");

                var end = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
                var nextRead = DateTime.UtcNow.AddSeconds(5);
                while (DateTime.UtcNow < end && !EmergencyTriggered)
                {
                    controller.Tick();
                    if (DateTime.UtcNow >= nextRead)
                    {
                        Console.WriteLine(transport.TryGetDytcPerformance(out var mode)
                            ? $"dytcGet=0x{mode:X}"
                            : "dytcGet=unavailable");
                        nextRead = DateTime.UtcNow.AddSeconds(5);
                    }

                    Thread.Sleep(500);
                }
            }
            finally
            {
                controller.RestoreDefault();
                // t13 必修-5：清标志前捕获中断状态——ClearEmergencyRestore 会清
                // _emergencyTriggered，尾部再读是死逻辑（恒 return 0）。
                interrupted = EmergencyTriggered;
                ClearEmergencyRestore();
            }

            return interrupted ? NotCoveredExitCode : 0;
        });
    }

    private static int RunDytcQuery()
        => Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            Console.WriteLine($"dytcQuery=0x{transport.QueryDytc():X} (实测应返回 0x{EnergyDrvProtocol.DytcQueryResult:X})");
            return 0;
        });

    private static int RunDytcGet()
        => Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            Console.WriteLine(transport.TryGetDytcPerformance(out var mode)
                ? $"dytcGet=0x{mode:X}"
                : "dytcGet=unavailable");
            return 0;
        });

    private static int RunDytcSet()
        => Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            var initial = transport.TryGetDytcPerformance(out var mode) ? mode : (uint?)null;
            Console.WriteLine(initial is { } value ? $"initial=0x{value:X}" : "initial=unavailable");

            SetEmergencyRestore(() => RestoreDytcSet(transport, initial));
            var restored = false;
            var interrupted = false;
            try
            {
                // t13 必修-3：注册钩子→首写微窗口内急停后不得再拉 DYTC 档。
                if (EmergencyTriggered)
                {
                    return NotCoveredExitCode;
                }

                EnsureWriteSucceeded(
                    transport.SetDytcPerformance(EnergyDrvProtocol.DytcPerformanceSetRequest),
                    "写 DYTC 性能档");
                Console.WriteLine($"set=0x{EnergyDrvProtocol.DytcPerformanceSetRequest:X}");
            }
            finally
            {
                restored = RestoreDytcSet(transport, initial);
                // t13 必修-3：清标志前捕获中断状态（清标志后尾部再读恒 0）。
                interrupted = EmergencyTriggered;
                ClearEmergencyRestore();
            }

            EnsureWriteSucceeded(restored, "回写 NORMAL/初始档");
            return interrupted ? NotCoveredExitCode : 0;
        });

    /// <summary>
    /// 写 NORMAL 并（有初始档时）写回初始 DYTC 档；返回是否全部成功。
    /// 无初始档（<paramref name="initial"/> 为 null）只停续保、不写任何 DYTC 值。
    /// </summary>
    private static bool RestoreDytcSet(EnergyDrvTransport transport, uint? initial)
    {
        var succeeded = transport.WriteMaxCooling(false);
        if (!succeeded)
        {
            Console.Error.WriteLine("写强冷 NORMAL 失败（设备写入返回失败）");
        }

        if (initial is { } mode)
        {
            var restored = transport.RestoreDytcPerformance(mode);
            if (restored)
            {
                Console.WriteLine($"restored=0x{mode:X}");
            }
            else
            {
                Console.Error.WriteLine("写回初始 DYTC 档失败（设备写入返回失败）");
            }

            succeeded &= restored;
        }
        else
        {
            Console.WriteLine("initial 读不到，不写任何 DYTC 回写值");
        }

        return succeeded;
    }

    private static void EnsureWriteSucceeded(bool succeeded, string operation)
    {
        if (!succeeded)
        {
            throw new Win32Exception($"{operation}失败（设备写入返回失败）");
        }
    }

    private static int RunMaxCoolingRead()
        => Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            Console.WriteLine($"maxCoolingState={transport.ReadMaxCoolingState()} (133=NORMAL, 3=FAST)");
            return 0;
        });

    private static int RunFlip()
        => Execute(() =>
        {
            var transport = new EnergyDrvTransport();
            SetEmergencyRestore(() => transport.WriteMaxCooling(false));
            var interrupted = false;
            try
            {
                // t13 必修-3：注册钩子→首写微窗口内急停后不得再拉 FAST 档。
                if (EmergencyTriggered)
                {
                    return NotCoveredExitCode;
                }

                EnsureWriteSucceeded(transport.WriteMaxCooling(true), "写强冷 FAST");
                Thread.Sleep(200);
                Console.WriteLine($"afterFast200ms={transport.ReadMaxCoolingState()} (期望 3=FAST)");

                EnsureWriteSucceeded(transport.WriteMaxCooling(false), "写强冷 NORMAL");
                Thread.Sleep(200);
                Console.WriteLine($"afterNormal200ms={transport.ReadMaxCoolingState()} (期望 133=NORMAL)");
            }
            finally
            {
                // 退出兜底 best-effort：失败已在主路径暴露，不覆盖原始异常。
                transport.WriteMaxCooling(false);
                // t13 必修-3：清标志前捕获中断状态（清标志后尾部再读恒 0）。
                interrupted = EmergencyTriggered;
                ClearEmergencyRestore();
            }

            return interrupted ? NotCoveredExitCode : 0;
        });

    private static int RunSleepGuard(Dictionary<string, string?> options)
    {
        if (!TryGetBoundedInt(options, "minutes", 6, 1, 30, out var minutes))
        {
            return UsageExitCode;
        }

        return Execute(() =>
        {
            using var guard = new ExecutionStateSleepGuard();
            guard.Enable();
            Console.WriteLine(
                "sleepGuard=enabled flags=ES_CONTINUOUS|ES_SYSTEM_REQUIRED|ES_DISPLAY_REQUIRED " +
                $"hold={minutes}min");
            Console.WriteLine(
                "Event 核查（需息屏 5+ 分钟后人工执行）：Id=506 验证息屏窗口无新型待机；" +
                "恢复输入后再查 Id=507。" +
                "Get-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Microsoft-Windows-Kernel-Power'; Id=506}");
            Thread.Sleep(TimeSpan.FromMinutes(minutes));
            Console.WriteLine("sleepGuard=releasing");
            return 0;
        });
    }

    private static int Execute(Func<int> action)
    {
        try
        {
            return action();
        }
        catch (Win32Exception ex)
        {
            Console.WriteLine($"notCovered: Win32 失败（设备缺失/无权限）：{ex.Message}");
            return NotCoveredExitCode;
        }
        catch (IOException ex)
        {
            Console.WriteLine($"notCovered: IO 失败：{ex.Message}");
            return NotCoveredExitCode;
        }
        catch (UnauthorizedAccessException ex)
        {
            Console.WriteLine($"notCovered: 权限不足：{ex.Message}");
            return NotCoveredExitCode;
        }
        catch (DllNotFoundException ex)
        {
            Console.WriteLine($"notCovered: 系统 API 不可用：{ex.Message}");
            return NotCoveredExitCode;
        }
        catch (EntryPointNotFoundException ex)
        {
            Console.WriteLine($"notCovered: 系统 API 入口缺失：{ex.Message}");
            return NotCoveredExitCode;
        }
        catch (PlatformNotSupportedException ex)
        {
            Console.WriteLine($"notCovered: 平台不支持：{ex.Message}");
            return NotCoveredExitCode;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"error: {ex}");
            return 1;
        }
    }

    private static void TickFor(EnergyDrvFanController controller, TimeSpan duration)
    {
        var end = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < end && !EmergencyTriggered)
        {
            controller.Tick();
            Thread.Sleep(500);
        }
    }

    private static string Format(double? value) => value?.ToString("0.0") ?? "n/a";

    private static bool TryGetBoundedInt(
        Dictionary<string, string?> options,
        string name,
        int defaultValue,
        int min,
        int max,
        out int value)
    {
        value = defaultValue;
        if (!options.TryGetValue(name, out var raw) || raw is null)
        {
            return true;
        }

        if (!int.TryParse(raw, out var parsed) || parsed < min || parsed > max)
        {
            Console.Error.WriteLine($"--{name} 必须是 {min}..{max} 的整数（收到 '{raw}'）。");
            return false;
        }

        value = parsed;
        return true;
    }

    private static Dictionary<string, string?> ParseOptions(string[] args)
    {
        var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (!arg.StartsWith("--", StringComparison.Ordinal))
            {
                throw new FormatException($"未知参数 '{arg}'（选项必须以 -- 开头）。");
            }

            var name = arg[2..];
            string? value = null;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                value = args[++i];
            }

            options[name] = value;
        }

        return options;
    }

    private static int Unknown(string command)
    {
        Console.Error.WriteLine($"未知命令 '{command}'。");
        PrintUsage();
        return UsageExitCode;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            LenovoFanGuard CLI — 实机验证工具（Phase 2）

            Usage: LenovoFanGuard.Cli <command> [options]

            Commands:
              telemetry   [--samples 1..60]        读 LHM 温度/功耗/占用（无管理员时降级 GetSystemTimes）
              levels      [--hold-seconds 1..60]   依次切换 EcAuto→DytcPerformance→MaxCooling→EcAuto
              max         [--seconds 1..300]       强冷 + 8.95s 续保，停止续保后轮询固件自动回落（上限 30s，记实际耗时）
              dytc        [--seconds 1..300]       DYTC 性能档 + 30s 续保
              dytc-query                           DYTC Query（实测应返回 0x50000101）
              dytc-get                             DYTC GET 原始档位
              dytc-set                             写 0x0012B001 后 best-effort 回写初始档
              maxcool-read                         读强冷状态（133=NORMAL, 3=FAST）
              flip                                 FAST→200ms→读→NORMAL→200ms→读
              sleepguard  [--minutes 1..30]        挂机护航 Enable 后等待，Dispose 释放

            Exit codes: 0 success, 2 usage, 3 notCovered (device/permission/Win32, or emergency interrupt), 1 unexpected.
            """);
    }
}

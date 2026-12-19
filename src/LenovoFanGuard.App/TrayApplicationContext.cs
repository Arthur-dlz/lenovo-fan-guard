using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Diagnostics;
using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Persistence;
using LenovoFanGuard.Core.Power;
using LenovoFanGuard.Core.Telemetry;
using Microsoft.Win32;

namespace LenovoFanGuard.App;

/// <summary>
/// 托盘主体：动态温度图标、Auto/ForceMax/Normal 三模式、挂机护航、纯黑护屏、仪表盘与退出兜底。
/// 线程约定：所有 WinForms/NotifyIcon/控制器写操作都在 UI 线程；遥测在后台 1s 采样，
/// 通过锁 + 标志交给 500ms 的 UI 定时器处理，绝不跨线程碰控件。
/// </summary>
internal sealed class TrayApplicationContext : ApplicationContext
{
    private const int ActivePollIntervalMs = 500;
    private const int TelemetrySampleSeconds = 1;
    private const int TelemetryFailureThreshold = 3;

    private readonly JsonConfigStore _store;
    private readonly ThermalPolicyConfig _config;
    private readonly EnergyDrvTransport _transport;
    private readonly LibreHardwareTelemetryProvider _lhm;
    private readonly HwInfoTelemetryProvider _hwinfo;
    private readonly CpuUsageEnrichingProvider _telemetry;
    private readonly ExecutionStateSleepGuard _sleepGuard;
    private readonly AutoThermalPolicy _policy;
    private readonly RollingJsonlLogWriter _runtimeLog;
    private NotifyIcon _notifyIcon = null!;
    private ContextMenuStrip _menu = null!;
    private ToolStripMenuItem _currentModeItem = null!;
    private ToolStripMenuItem _autoItem = null!;
    private ToolStripMenuItem _forceMaxItem = null!;
    private ToolStripMenuItem _normalItem = null!;
    private ToolStripMenuItem _sleepGuardItem = null!;
    private ToolStripMenuItem _startupTaskItem = null!;
    private bool? _startupTaskRegistered;
    private bool _startupTaskBusy;
    private bool _startupTaskQueryInFlight;
    private ToolStripMenuItem _timeoutMenu = null!;
    private ToolStripMenuItem _timeout2hItem = null!;
    private ToolStripMenuItem _timeout3hItem = null!;
    private ToolStripMenuItem _timeout4hItem = null!;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly CancellationTokenSource _telemetryCts = new();
    private readonly Task _telemetryTask;
    private readonly object _snapshotGate = new();
    private readonly ShutdownCoordinator _shutdown = new();
    private readonly uint? _initialDytcMode;
    private readonly IEnergyDrvTransport _controllerTransport;

    private EnergyDrvFanController _controller;
    private TelemetrySnapshot? _latestSnapshot;
    private int _consecutiveFailures;
    private bool _telemetryFailing;
    private bool _telemetryFellBack;
    private int _pendingTelemetryTransition;
    private bool _timeoutNotified;
    private string? _notifiedWriteFailure;
    private DateTimeOffset _lastPolicyEvaluation = DateTimeOffset.UtcNow;
    private Icon? _currentIcon;
    private int _iconTemperature = int.MinValue;
    private int _iconBucket = -1;
    private DashboardForm? _dashboard;
    private BlackoutScreenForm? _blackout;
    private bool _blackoutTemporarySleepGuard;
    private (string Title, string Text)? _startupNotice;
    private bool _probeNoticeChecked;
    private bool _pendingPawnIoDialog;
    private bool _pawnIoDialogOpen;
    private static readonly string PawnIoOfficialHost = new Uri(TelemetryStatusText.PawnIoOfficialUrl).Host;

    public TrayApplicationContext()
    {
        _store = new JsonConfigStore();
        _config = _store.Load();
        ThermalPolicyConfigSanitizer.Sanitize(_config);

        _transport = new EnergyDrvTransport();
        // 初始 DYTC 档只抓一次：必须在任何 SetLevel(DytcPerformance) 之前。
        // 控制器重建（改安全超时）时若再 GET，会读到我们刚写入的 0x12B001，退出时把
        // 用户/BIOS 原始档写坏；因此用回放初始档的传输包装喂给控制器。
        _initialDytcMode = _transport.TryGetDytcPerformance(out var initialDytcMode) ? initialDytcMode : null;
        _controllerTransport = new FixedInitialDytcTransport(_transport, _initialDytcMode);
        _controller = new EnergyDrvFanController(_controllerTransport, maxCoolingSafetyTimeout: _config.ForceMaxTimeout);
        _lhm = new LibreHardwareTelemetryProvider();
        _hwinfo = new HwInfoTelemetryProvider();
        // 三级降级链：LHM 有限温度 → HWiNFO 共享内存（Source=HwInfo）→ SystemTimes 兜底；
        // 占用率由 enricher 独立补齐（只补 null 不救败，连续失败判定不受影响）。
        _telemetry = new CpuUsageEnrichingProvider(new FallbackTelemetryProvider(
            _lhm,
            new FallbackTelemetryProvider(_hwinfo, new SystemTimesTelemetryProvider())));
        _sleepGuard = new ExecutionStateSleepGuard();
        _policy = new AutoThermalPolicy(_config);
        _runtimeLog = new RollingJsonlLogWriter();

        BuildTray();

        // ForceMax 不跨重启续期：持久化的强冷一律回落 Auto，避免“每 3 小时内重启一次”绕过 24×7 红线。
        if (_config.Mode == ThermalMode.ForceMax)
        {
            _config.Mode = ThermalMode.Auto;
            TrySave();
            _startupNotice = ("上次强冷未正常结束", "已回落自动温控（DYTC 性能档），如需强冷请重新选择 ForceMax。");
        }

        try
        {
            ApplyModeLevel(_config.Mode);
        }
        catch (Exception ex)
        {
            _startupNotice = ("初始档位切换失败", ex.Message);
            try
            {
                _controller.RestoreDefault();
            }
            catch
            {
                // 设备缺失时无档位可恢复。
            }
        }

        if (_config.SleepGuardEnabled)
        {
            try
            {
                _sleepGuard.Enable();
            }
            catch (Exception ex)
            {
                _startupNotice ??= ("挂机护航开启失败", ex.Message);
            }
        }

        _lastPolicyEvaluation = DateTimeOffset.UtcNow;

        _timer = new System.Windows.Forms.Timer { Interval = ActivePollIntervalMs };
        _timer.Tick += OnTimerTick;
        _timer.Start();

        _telemetryTask = Task.Run(TelemetryLoopAsync);

        SystemEvents.SessionEnding += OnSessionEnding;
        Application.ApplicationExit += OnApplicationExit;

        UpdateMenuState();
    }

    /// <summary>异常/关机路径的最小兜底：回写 NORMAL 与初始 DYTC 档，不碰 UI 资源。</summary>
    internal void EmergencyShutdown()
    {
        // 冻结 tick/菜单等后续改档，确保下面的安全回写不被覆盖；本调用幂等。
        _shutdown.BeginSessionEnding();

        try
        {
            _controller.RestoreDefault();
        }
        catch
        {
            // RestoreDefault 正常不抛；设备缺失/无权限时由 Program 的直连 NORMAL 写兜底。
        }

        // 直连 NORMAL 兜底：收尾现场无法再弹提示，写入结果只能 best-effort。
        _transport.WriteMaxCooling(false);
    }

    private void BuildTray()
    {
        _currentModeItem = new ToolStripMenuItem("当前档位：—") { Enabled = false };
        _autoItem = new ToolStripMenuItem("自动温控（Auto）", null, (_, _) => TrySetMode(ThermalMode.Auto));
        _forceMaxItem = new ToolStripMenuItem("锁死强冷（ForceMax）", null, (_, _) => TrySetMode(ThermalMode.ForceMax));
        _normalItem = new ToolStripMenuItem("归还 EC 自主（Normal）", null, (_, _) => TrySetMode(ThermalMode.Normal));
        _sleepGuardItem = new ToolStripMenuItem("后台挂机护航", null, (_, _) => ToggleSleepGuard());
        var blackoutItem = new ToolStripMenuItem("纯黑护屏", null, (_, _) => ShowBlackout());
        var dashboardItem = new ToolStripMenuItem("仪表盘", null, (_, _) => ShowDashboard());
        _startupTaskItem = new ToolStripMenuItem(
            "开机静默自启（管理员）",
            null,
            (_, _) => _ = ToggleStartupTaskAsync());

        _timeoutMenu = new ToolStripMenuItem("强冷安全超时");
        // 超时值以 ThermalPolicyConfigSanitizer 公开常量为唯一来源（集成评审修-3）。
        _timeout2hItem = CreateTimeoutItem("2 小时", ThermalPolicyConfigSanitizer.MinForceMaxTimeout);
        _timeout3hItem = CreateTimeoutItem("3 小时（默认）", ThermalPolicyConfigSanitizer.DefaultForceMaxTimeout);
        _timeout4hItem = CreateTimeoutItem("4 小时", ThermalPolicyConfigSanitizer.MaxForceMaxTimeout);
        _timeoutMenu.DropDownItems.AddRange(new ToolStripItem[]
        {
            _timeout2hItem, _timeout3hItem, _timeout4hItem,
        });

        var exitItem = new ToolStripMenuItem("退出", null, (_, _) => ExitThread());

        _menu = new ContextMenuStrip();
        _menu.Items.AddRange(new ToolStripItem[]
        {
            _currentModeItem,
            new ToolStripSeparator(),
            _autoItem,
            _forceMaxItem,
            _normalItem,
            new ToolStripSeparator(),
            _sleepGuardItem,
            blackoutItem,
            dashboardItem,
            _startupTaskItem,
            _timeoutMenu,
            new ToolStripSeparator(),
            exitItem,
        });

        _menu.Opening += (_, _) =>
        {
            // 先用上次已知状态，再后台查一次回填；schtasks 最坏 10s 超时不能卡 UI。
            if (_startupTaskRegistered is { } registered)
            {
                _startupTaskItem.Checked = registered;
            }

            _ = RefreshStartupTaskStateAsync();
        };

        _currentIcon = CreateTemperatureIcon(TemperatureBand.Unknown, null);
        _notifyIcon = new NotifyIcon
        {
            Icon = _currentIcon,
            Text = "LenovoFanGuard",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowDashboard();
    }

    private ToolStripMenuItem CreateTimeoutItem(string text, TimeSpan timeout)
    {
        var item = new ToolStripMenuItem(text);
        item.Click += (_, _) => SetForceMaxTimeout(timeout);
        return item;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        _shutdown.TryRunTimerTick(HandleTimerTick);

        // C3：模态 TaskDialog 必须在释放 ShutdownCoordinator._gate 后弹出，
        // 避免阻塞非 UI 线程的 BeginSessionEnding/TryBeginShutdown 急停回写。
        if (_pendingPawnIoDialog && !_pawnIoDialogOpen && !_shutdown.IsStopping)
        {
            _pendingPawnIoDialog = false;
            ShowPawnIoMissingDialog();
        }
    }

    private void HandleTimerTick()
    {
        if (_startupNotice is { } notice)
        {
            _startupNotice = null;
            ShowBalloon(notice.Title, notice.Text, ToolTipIcon.Warning);
        }

        try
        {
            _controller.Tick();
            // 退出兜底/续保写失败不在控制器里抛：这里消费 LastWriteFailure 并弹一次托盘提示。
            if (_controller.LastWriteFailure is { } writeFailure && writeFailure != _notifiedWriteFailure)
            {
                _notifiedWriteFailure = writeFailure;
                ShowBalloon("风扇写设备失败", writeFailure, ToolTipIcon.Error);
            }

            var timedOut = _controller.MaxCoolingTimedOut;
            if (timedOut && !_timeoutNotified)
            {
                HandleSafetyTimeout();
            }
        }
        catch (Exception ex)
        {
            ShowBalloon("风扇续保失败", ex.Message, ToolTipIcon.Error);
        }

        HandleTelemetryTransition();
        MaybeShowProbeDiagnosticBalloon();
        EvaluateAutoPolicy();
        RefreshTray();
        UpdateMenuState();
        WriteRuntimeLogEntry();
    }

    private void WriteRuntimeLogEntry()
    {
        TelemetrySnapshot? snapshot;
        lock (_snapshotGate)
        {
            snapshot = _latestSnapshot;
        }

        _runtimeLog.Write(new RuntimeLogEntry(
            TimestampUtc: DateTimeOffset.UtcNow,
            CpuPackageTempC: snapshot?.CpuPackageTemperatureCelsius,
            MaxCoreTempC: snapshot?.MaxCoreTemperatureCelsius,
            PackagePowerW: snapshot?.PackagePowerWatts,
            CpuUsagePercent: snapshot?.CpuUsagePercent,
            IsThermalThrottling: snapshot?.IsThermalThrottling ?? false,
            FanLevel: _controller.CurrentLevel.ToString(),
            Mode: _config.Mode.ToString(),
            SleepGuardActive: _sleepGuard.IsActive,
            BlackoutTemporary: _blackoutTemporarySleepGuard,
            TelemetrySource: snapshot?.Source.ToString() ?? "None",
            ProbeDiagnosticState: _lhm.DiagnosticState.ToString()));
    }

    private void HandleSafetyTimeout()
    {
        if (_shutdown.IsStopping)
        {
            return;
        }

        // 先记本地已提示：controller.SetLevel/RestoreDefault 都会清 MaxCoolingTimedOut。
        _timeoutNotified = true;
        _config.Mode = ThermalMode.Auto;
        _policy.Reset();
        _lastPolicyEvaluation = DateTimeOffset.UtcNow;

        // 配置持久化与硬件档位不得分叉、虚报成功：硬件回落失败时不 TrySave、不弹「已回落」。
        // RestoreDefault 成功才把 CurrentLevel 落到 EcAuto；LastWriteFailure 是粘性
        // 「上次失败」通道（成功后不清空），不能用 is null 判本次成功——catch 路径
        // 必先经 EnsureWrite 的 RecordWriteFailure，恒非空。
        var hardwareRestored = false;
        var restoredLevel = FanLevel.EcAuto;
        try
        {
            if (!_shutdown.TryRunHardwareWrite(() => _controller.SetLevel(FanLevel.DytcPerformance)))
            {
                // t13 评审修-4：TryRunHardwareWrite 返 false 仅是收尾闸门跳过写入（IsStopping），
                // 跳过≠写失败，不得弹「自动回落失败（设备写入异常）」误报；沿用 TrySetMode 的
                // 静默处理，收尾路径自会做 NORMAL 兜底。
                return;
            }

            hardwareRestored = true;
            restoredLevel = FanLevel.DytcPerformance;
        }
        catch
        {
            try
            {
                _controller.RestoreDefault();
                hardwareRestored = _controller.CurrentLevel == FanLevel.EcAuto;
                restoredLevel = FanLevel.EcAuto;
            }
            catch
            {
                // 保持 NORMAL 兜底。
            }
        }

        if (!hardwareRestored)
        {
            UpdateMenuState();
            ShowBalloon(
                "强冷安全超时",
                "强冷已满安全时限，但自动回落失败（设备写入异常）。请手动检查风扇档位。",
                ToolTipIcon.Warning);
            return;
        }

        TrySave();
        UpdateMenuState();
        var levelName = restoredLevel == FanLevel.DytcPerformance
            ? "自动温控（DYTC 性能档）"
            : "EC 自主控制（NORMAL）";
        ShowBalloon(
            "强冷安全超时",
            $"强冷已满安全时限，已回落至{levelName}。如需继续强冷请重新选择 ForceMax。",
            ToolTipIcon.Warning);
    }

    private void EvaluateAutoPolicy()
    {
        if (_config.Mode != ThermalMode.Auto || _telemetryFailing)
        {
            return;
        }

        TelemetrySnapshot? snapshot;
        lock (_snapshotGate)
        {
            snapshot = _latestSnapshot;
        }

        if (snapshot is null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var elapsedSeconds = (now - _lastPolicyEvaluation).TotalSeconds;
        _lastPolicyEvaluation = now;
        if (elapsedSeconds <= 0)
        {
            return;
        }

        var next = _policy.Evaluate(snapshot, _controller.CurrentLevel, elapsedSeconds);
        if (next is not { } level)
        {
            return;
        }

        if (level == FanLevel.MaxCooling)
        {
            // 自动温控重新触发强冷：允许下一轮 3h 超时再次提示。
            _timeoutNotified = false;
        }

        try
        {
            _controller.SetLevel(level);
            UpdateMenuState();
        }
        catch (Exception ex)
        {
            ShowBalloon("自动温控切换失败", ex.Message, ToolTipIcon.Warning);
        }
    }

    private void HandleTelemetryTransition()
    {
        int transition;
        lock (_snapshotGate)
        {
            transition = _pendingTelemetryTransition;
            _pendingTelemetryTransition = 0;
        }

        switch (transition)
        {
            case 1:
                ShowBalloon("传感器连续读取失败", FallBackFromTelemetryFailure(), ToolTipIcon.Warning);
                break;

            case 2:
                _telemetryFellBack = false;
                ShowBalloon("传感器已恢复", "遥测读取恢复正常，自动温控继续。", ToolTipIcon.Info);
                break;
        }
    }

    private void MaybeShowProbeDiagnosticBalloon()
    {
        if (_probeNoticeChecked)
        {
            return;
        }

        TelemetrySnapshot? snapshot;
        bool telemetryFailing;
        lock (_snapshotGate)
        {
            snapshot = _latestSnapshot;
            telemetryFailing = _telemetryFailing;
        }

        if (snapshot is null && !telemetryFailing)
        {
            return;
        }

        _probeNoticeChecked = true;
        if (snapshot?.EffectiveTemperatureCelsius is not null)
        {
            return;
        }

        var state = _lhm.DiagnosticState;
        var error = _lhm.LastError;
        if (TelemetryStatusText.ShouldPromptPawnIoMissing(state, snapshot, _config.SuppressPawnIoPrompt))
        {
            _pendingPawnIoDialog = true;
            return;
        }

        if (state is ProbeDiagnosticState.InsufficientPrivileges
            or ProbeDiagnosticState.OpenFailed)
        {
            var guidance = TelemetryStatusText.FormatProbeGuidance(state, error);
            if (!string.IsNullOrEmpty(guidance))
            {
                ShowBalloon("温度探针诊断提示", guidance, ToolTipIcon.Warning);
            }
        }
    }

    private void ShowPawnIoMissingDialog()
    {
        if (_pawnIoDialogOpen || _shutdown.IsStopping)
        {
            return;
        }

        _pawnIoDialogOpen = true;
        try
        {
            var openButton = new TaskDialogCommandLinkButton("打开官网下载", TelemetryStatusText.PawnIoOfficialUrl);
            var copyButton = new TaskDialogCommandLinkButton("复制 winget 命令", TelemetryStatusText.PawnIoWingetCommand);
            var laterButton = new TaskDialogButton("稍后");
            var verification = new TaskDialogVerificationCheckBox("下次不再提示") { Checked = false };

            var page = new TaskDialogPage
            {
                Caption = "LenovoFanGuard — 未检测到 PawnIO 驱动",
                Heading = "无法读取 CPU 温度传感器",
                Text = "未检测到 PawnIO 驱动，且当前未获取到 HWiNFO64 共享内存温度。\n\n"
                       + "安装 PawnIO 官方驱动后即可恢复温度读取，也可直接复制 winget 命令安装。",
                Icon = TaskDialogIcon.Warning,
                Verification = verification,
                DefaultButton = laterButton,
                Buttons = { openButton, copyButton, laterButton },
            };

            var result = TaskDialog.ShowDialog(page);
            if (verification.Checked)
            {
                _config.SuppressPawnIoPrompt = true;
                TrySave();
            }

            if (result == openButton)
            {
                OpenPawnIoOfficialUrl(TelemetryStatusText.PawnIoOfficialUrl);
            }
            else if (result == copyButton)
            {
                try
                {
                    Clipboard.SetText(TelemetryStatusText.PawnIoWingetCommand);
                    ShowBalloon("已复制安装命令", TelemetryStatusText.PawnIoWingetCommand, ToolTipIcon.Info);
                }
                catch (Exception ex)
                {
                    ShowBalloon("复制命令失败", ex.Message, ToolTipIcon.Warning);
                }
            }
        }
        catch
        {
            ShowBalloon(
                "温度探针诊断提示",
                TelemetryStatusText.FormatProbeGuidance(ProbeDiagnosticState.PawnIoMissing),
                ToolTipIcon.Warning);
        }
        finally
        {
            _pawnIoDialogOpen = false;
        }
    }

    private void OpenPawnIoOfficialUrl(string url)
    {
        try
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttps
                || !string.Equals(uri.Host, PawnIoOfficialHost, StringComparison.OrdinalIgnoreCase))
            {
                ShowBalloon("无法打开下载链接", "链接校验未通过，已拒绝打开。", ToolTipIcon.Warning);
                return;
            }

            using var _ = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            ShowBalloon(
                "打开下载链接失败",
                $"请手动访问 {TelemetryStatusText.PawnIoOfficialUrl}（{ex.Message}）",
                ToolTipIcon.Warning);
        }
    }

    /// <summary>连续失败兜底；返回如实描述本次是否真的改了档位的提示文案。</summary>
    private string FallBackFromTelemetryFailure()
    {
        var shouldFallBack = TelemetryFailureFallback.ShouldFallBack(_config.Mode, _controller.CurrentLevel);
        if (!shouldFallBack)
        {
            return _config.Mode == ThermalMode.Normal
                ? "当前为 Normal 模式，档位保持 EC 自主，未做切换；请检查管理员权限或 LibreHardwareMonitor 可用性。"
                : "自动温控当前已在 DYTC 性能档，未触发切换；请检查管理员权限或 LibreHardwareMonitor 可用性。";
        }

        _config.Mode = ThermalMode.Auto;
        _timeoutNotified = false;
        _policy.Reset();
        _lastPolicyEvaluation = DateTimeOffset.UtcNow;

        // 配置持久化与硬件档位不得分叉、虚报成功：RestoreDefault 失败不置 _telemetryFellBack、不 persist。
        // 用 CurrentLevel==EcAuto 判回落成功（LastWriteFailure 是粘性通道，catch 路径恒非空）。
        // 文案区分实际落档：SetLevel 成功=DytcPerformance，RestoreDefault 兜底=EcAuto。
        var hardwareRestored = false;
        var restoredLevel = FanLevel.EcAuto;
        try
        {
            _controller.SetLevel(FanLevel.DytcPerformance);
            hardwareRestored = true;
            restoredLevel = FanLevel.DytcPerformance;
        }
        catch
        {
            try
            {
                _controller.RestoreDefault();
                hardwareRestored = _controller.CurrentLevel == FanLevel.EcAuto;
                restoredLevel = FanLevel.EcAuto;
            }
            catch
            {
                // NORMAL 兜底。
            }
        }

        if (!hardwareRestored)
        {
            UpdateMenuState();
            return "回落安全策略失败（设备写入异常），请检查硬件连接。";
        }

        _telemetryFellBack = true;
        TrySave();
        UpdateMenuState();
        var levelName = restoredLevel == FanLevel.DytcPerformance
            ? "DYTC 性能档"
            : "EC 自主控制（NORMAL）";
        return $"已回落安全策略（{levelName}），请检查管理员权限或 LibreHardwareMonitor 可用性。";
    }

    private async Task TelemetryLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(TelemetrySampleSeconds));
            while (await timer.WaitForNextTickAsync(_telemetryCts.Token).ConfigureAwait(false))
            {
                var ok = false;
                TelemetrySnapshot? snapshot = null;
                try
                {
                    if (_telemetry.TryRead(out var read))
                    {
                        ok = true;
                        snapshot = read;
                    }
                }
                catch
                {
                    ok = false;
                }

                lock (_snapshotGate)
                {
                    if (ok)
                    {
                        _latestSnapshot = snapshot;
                        _consecutiveFailures = 0;
                        if (_telemetryFailing)
                        {
                            _telemetryFailing = false;
                            _pendingTelemetryTransition = 2;
                        }
                    }
                    else
                    {
                        _consecutiveFailures++;
                        if (_consecutiveFailures >= TelemetryFailureThreshold && !_telemetryFailing)
                        {
                            _telemetryFailing = true;
                            _pendingTelemetryTransition = 1;
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 正常退出。
        }
        catch
        {
            // 后台线程不得把异常抛给进程。
        }
    }

    private bool TrySetMode(ThermalMode mode)
    {
        try
        {
            if (!_shutdown.TryRunHardwareWrite(() => ApplyModeLevel(mode)))
            {
                return false;
            }
        }
        catch (Exception ex)
        {
            // SetLevel 写失败抛 Win32Exception：异常提示已覆盖，避免下个 tick 再弹一次。
            _notifiedWriteFailure = _controller.LastWriteFailure;
            ShowBalloon("模式切换失败", ex.Message, ToolTipIcon.Error);
            return false;
        }

        _config.Mode = mode;
        // 用户手动选档后，“本次连续失败已回落”这一历史不再代表当前档位状态。
        _telemetryFellBack = false;
        _timeoutNotified = false;
        _policy.Reset();
        _lastPolicyEvaluation = DateTimeOffset.UtcNow;
        TrySave();
        UpdateMenuState();
        return true;
    }

    private void ApplyModeLevel(ThermalMode mode) => ApplyModeLevel(_controller, mode);

    private static void ApplyModeLevel(EnergyDrvFanController controller, ThermalMode mode)
    {
        switch (mode)
        {
            case ThermalMode.ForceMax:
                controller.SetLevel(FanLevel.MaxCooling);
                break;
            case ThermalMode.Normal:
                controller.SetLevel(FanLevel.EcAuto);
                break;
            default:
                controller.SetLevel(FanLevel.DytcPerformance);
                break;
        }
    }

    private void SetForceMaxTimeout(TimeSpan timeout)
    {
        // 重选同值不重置 3h 安全窗口：换超时才重建控制器（SetLevel(MaxCooling) 会重置 deadline）。
        if (_config.ForceMaxTimeout == timeout)
        {
            return;
        }

        // 整个“换控制器 + 切档 + 换配置”在同一闸门内完成：收尾开始后直接放弃，
        // 且不会出现“控制器已换、配置未换”的撕裂（新控制器先在局部变量上切档）。
        bool applied;
        try
        {
            applied = _shutdown.TryRunHardwareWrite(() =>
            {
                var newController = new EnergyDrvFanController(
                    _controllerTransport,
                    maxCoolingSafetyTimeout: timeout);
                ApplyModeLevel(newController, _config.Mode);
                // 集成评审修-1：换实例收旧——旧控制器的安全看门狗必须 Dispose，
                // 否则到点仍经共享传输写 NORMAL 与新控制器 8.95s 续保对打。
                var oldController = _controller;
                _controller = newController;
                oldController.Dispose();
                _config.ForceMaxTimeout = timeout;
                _timeoutNotified = false;
                _policy.Reset();
                _lastPolicyEvaluation = DateTimeOffset.UtcNow;
                TrySave();
            });
        }
        catch (Exception ex)
        {
            // ApplyModeLevel 写失败抛 Win32Exception：同上，标记已提示避免重复弹窗。
            _notifiedWriteFailure = _controller.LastWriteFailure;
            ShowBalloon("强冷超时设置失败", ex.Message, ToolTipIcon.Error);
            return;
        }

        if (!applied)
        {
            return;
        }

        UpdateMenuState();
        ShowBalloon("强冷安全超时", $"已设置为 {timeout.TotalHours:0} 小时（ForceMax 从本次起生效）。", ToolTipIcon.Info);
    }

    private void ToggleSleepGuard()
    {
        if (_blackout is { IsDisposed: false })
        {
            // 护屏期间必须保持 ES_DISPLAY_REQUIRED，否则纯黑屏会触发 S0 降速。
            ShowBalloon("护屏进行中", "纯黑护屏期间不能关闭挂机护航，请先按键/移动鼠标退出护屏。", ToolTipIcon.Info);
            return;
        }

        try
        {
            if (_sleepGuard.IsActive)
            {
                _sleepGuard.Disable();
                _config.SleepGuardEnabled = false;
                ShowBalloon("后台挂机护航", "已关闭。", ToolTipIcon.Info);
            }
            else
            {
                _sleepGuard.Enable();
                _config.SleepGuardEnabled = true;
                ShowBalloon("后台挂机护航", "已开启（ES_DISPLAY_REQUIRED 保持屏幕常亮）。", ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            ShowBalloon("后台挂机护航切换失败", ex.Message, ToolTipIcon.Error);
            return;
        }

        TrySave();
        UpdateMenuState();
    }

    private void ShowBlackout()
    {
        if (_blackout is { IsDisposed: false })
        {
            _blackout.Activate();
            return;
        }

        // 安全优先：护屏必须带 ES_DISPLAY_REQUIRED 护盾；护航起不来就不进入纯黑屏。
        var temporarySleepGuard = !_sleepGuard.IsActive;
        if (temporarySleepGuard)
        {
            try
            {
                _sleepGuard.Enable();
            }
            catch (Exception ex)
            {
                ShowBalloon("纯黑护屏未启动", $"挂机护航开启失败，为避免 S0 降速已取消护屏：{ex.Message}", ToolTipIcon.Error);
                return;
            }
        }

        BlackoutScreenForm form;
        try
        {
            form = new BlackoutScreenForm();
        }
        catch (Exception ex)
        {
            // 构造失败（Bounds/VirtualScreen/GDI）时临时护盾已开，必须在这里释放。
            try
            {
                if (temporarySleepGuard)
                {
                    _sleepGuard.Disable();
                }
            }
            catch
            {
                // 清理失败不掩盖主错误。
            }

            ShowBalloon("纯黑护屏启动失败", ex.Message, ToolTipIcon.Error);
            return;
        }

        // 先登记与订阅、再 Show：Show/OnShown 会泵消息，窗体可能在 Show 期间就关闭，
        // 若 FormClosed 在订阅前触发，临时 ES_DISPLAY_REQUIRED 护盾会泄漏。
        _blackout = form;
        _blackoutTemporarySleepGuard = temporarySleepGuard;
        form.FormClosed += (_, _) =>
        {
            _blackout = null;
            if (_blackoutTemporarySleepGuard)
            {
                _blackoutTemporarySleepGuard = false;
                try
                {
                    _sleepGuard.Disable();
                }
                catch
                {
                    // 护屏关闭时的释放失败不影响托盘。
                }
            }

            UpdateMenuState();
        };

        try
        {
            form.Show();
        }
        catch (Exception ex)
        {
            _blackout = null;
            _blackoutTemporarySleepGuard = false;
            try
            {
                if (temporarySleepGuard)
                {
                    _sleepGuard.Disable();
                }
            }
            catch
            {
                // 清理失败不掩盖主错误。
            }

            form.Dispose();
            ShowBalloon("纯黑护屏启动失败", ex.Message, ToolTipIcon.Error);
            return;
        }

        UpdateMenuState();
    }

    /// <summary>
    /// 菜单打开时在后台查任务状态并回填，绝不在 UI 线程同步等 schtasks（最坏 10s 超时）。
    /// 与 Toggle 在飞时跳过，避免用切换前的旧值覆盖 Checked。
    /// </summary>
    private async Task RefreshStartupTaskStateAsync()
    {
        if (_shutdown.IsShuttingDown || _startupTaskBusy || _startupTaskQueryInFlight)
        {
            return;
        }

        _startupTaskQueryInFlight = true;
        try
        {
            var registered = await Task.Run(StartupTaskHelper.IsRegistered);
            if (_shutdown.IsShuttingDown || _startupTaskBusy)
            {
                return;
            }

            _startupTaskRegistered = registered;
            _startupTaskItem.Checked = registered;
        }
        catch
        {
            // 查询失败保持已有勾选状态。
        }
        finally
        {
            _startupTaskQueryInFlight = false;
        }
    }

    private async Task ToggleStartupTaskAsync()
    {
        if (_shutdown.IsShuttingDown)
        {
            return;
        }

        _startupTaskBusy = true;
        _startupTaskItem.Enabled = false;
        try
        {
            var result = await Task.Run(StartupTaskHelper.Toggle);
            if (_shutdown.IsShuttingDown)
            {
                return;
            }

            _startupTaskRegistered = result.Registered;
            _startupTaskItem.Checked = result.Registered;
            ShowBalloon(
                result.Success ? "开机静默自启" : "开机静默自启设置失败",
                result.Message,
                result.Success ? ToolTipIcon.Info : ToolTipIcon.Error);
        }
        catch (Exception ex)
        {
            if (!_shutdown.IsShuttingDown)
            {
                ShowBalloon("开机静默自启设置失败", ex.Message, ToolTipIcon.Error);
            }
        }
        finally
        {
            _startupTaskBusy = false;
            if (!_shutdown.IsShuttingDown)
            {
                _startupTaskItem.Enabled = true;
            }
        }
    }

    private void ShowDashboard()
    {
        if (_dashboard is { IsDisposed: false })
        {
            if (_dashboard.WindowState == FormWindowState.Minimized)
            {
                _dashboard.WindowState = FormWindowState.Normal;
            }

            _dashboard.Activate();
            return;
        }

        var form = new DashboardForm(
            BuildDashboardData,
            _config,
            OnDashboardConfigChanged,
            TrySetMode,
            ToggleSleepGuard,
            OpenLogDirectory,
            () => OpenPawnIoOfficialUrl(TelemetryStatusText.PawnIoOfficialUrl));
        _dashboard = form;
        form.FormClosed += (_, _) => _dashboard = null;
        form.Show();
    }

    private void OpenLogDirectory()
    {
        try
        {
            var normalizedDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_runtimeLog.LogDirectory));
            bool RejectIfReparsePoint()
            {
                if (RollingJsonlLogWriter.IsReparsePoint(normalizedDir))
                {
                    ShowBalloon("无法打开日志目录", "检测到日志目录为重解析点（符号链接/联接点），已拒绝打开。", ToolTipIcon.Warning);
                    return true;
                }

                return false;
            }

            if (Directory.Exists(normalizedDir) && RejectIfReparsePoint())
            {
                return;
            }

            Directory.CreateDirectory(normalizedDir);
            if (RejectIfReparsePoint())
            {
                return;
            }

            var explorerPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                "explorer.exe");
            var startInfo = new ProcessStartInfo
            {
                FileName = explorerPath,
                UseShellExecute = false,
            };
            startInfo.ArgumentList.Add(normalizedDir);
            using var _ = Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            ShowBalloon("打开日志目录失败", ex.Message, ToolTipIcon.Warning);
        }
    }

    private DashboardData BuildDashboardData()
    {
        TelemetrySnapshot? snapshot;
        bool telemetryFailing;
        lock (_snapshotGate)
        {
            snapshot = _latestSnapshot;
            telemetryFailing = _telemetryFailing;
        }

        return new DashboardData(
            snapshot,
            _config.Mode,
            _controller.CurrentLevel,
            _controller.RemainingMaxCoolingTime,
            _config.ForceMaxTimeout,
            telemetryFailing,
            _telemetryFellBack,
            _timeoutNotified,
            _lhm.LastError,
            _lhm.DiagnosticState,
            _sleepGuard.IsActive,
            _blackoutTemporarySleepGuard,
            _config.SleepGuardEnabled,
            _blackout is { IsDisposed: false });
    }

    /// <summary>
    /// 仪表盘阈值变更回调：先按与启动相同的规则 ThermalPolicyConfigSanitizer.Sanitize（含范围钳制与低&lt;高），
    /// 再清空策略累计让新阈值下一拍立即生效，最后持久化；返回是否保存成功。
    /// </summary>
    private bool OnDashboardConfigChanged()
    {
        ThermalPolicyConfigSanitizer.Sanitize(_config);
        _policy.Reset();
        _lastPolicyEvaluation = DateTimeOffset.UtcNow;
        UpdateMenuState();
        return TrySave();
    }

    private void RefreshTray()
    {
        double? temperature = null;
        lock (_snapshotGate)
        {
            if (_latestSnapshot is { } snapshot)
            {
                temperature = snapshot.EffectiveTemperatureCelsius;
            }
        }

        var band = TemperatureBandClassifier.Classify(temperature);
        var rounded = band == TemperatureBand.Unknown ? int.MinValue : (int)Math.Round(temperature!.Value);
        var bucket = (int)band;

        if (rounded != _iconTemperature || bucket != _iconBucket)
        {
            var icon = CreateTemperatureIcon(band, temperature);
            var previous = _currentIcon;
            _notifyIcon.Icon = icon;
            _currentIcon = icon;
            previous?.Dispose();
            _iconTemperature = rounded;
            _iconBucket = bucket;
        }

        var text = $"LenovoFanGuard · {LevelText(_controller.CurrentLevel)} · " +
                   (band != TemperatureBand.Unknown ? $"{temperature!.Value:0}°C" : "温度不可用");
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    private void UpdateMenuState()
    {
        var mode = _config.Mode;
        _currentModeItem.Text = $"当前档位：{LevelText(_controller.CurrentLevel)}（模式 {ModeText(mode)}）";
        _autoItem.Checked = mode == ThermalMode.Auto;
        _forceMaxItem.Checked = mode == ThermalMode.ForceMax;
        _normalItem.Checked = mode == ThermalMode.Normal;
        _sleepGuardItem.Checked = _sleepGuard.IsActive;
        // 护屏期间禁用护航开关，避免用户中途把 ES_DISPLAY_REQUIRED 关掉。
        _sleepGuardItem.Enabled = _blackout is not { IsDisposed: false };
        _timeout2hItem.Checked = _config.ForceMaxTimeout == ThermalPolicyConfigSanitizer.MinForceMaxTimeout;
        _timeout3hItem.Checked = _config.ForceMaxTimeout == ThermalPolicyConfigSanitizer.DefaultForceMaxTimeout;
        _timeout4hItem.Checked = _config.ForceMaxTimeout == ThermalPolicyConfigSanitizer.MaxForceMaxTimeout;
    }

    /// <summary>保存配置；成功返回 true，失败弹托盘提示并返回 false（供仪表盘显示保存状态）。</summary>
    private bool TrySave()
    {
        try
        {
            _store.Save(_config);
            return true;
        }
        catch (Exception ex)
        {
            ShowBalloon("配置保存失败", ex.Message, ToolTipIcon.Warning);
            return false;
        }
    }

    private void ShowBalloon(string title, string text, ToolTipIcon icon)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(4000, title, text, icon);
        }
        catch
        {
            // 通知被系统策略抑制时不影响功能。
        }
    }

    private static Icon CreateTemperatureIcon(TemperatureBand band, double? temperature)
    {
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.Transparent);

            var color = band switch
            {
                TemperatureBand.Normal => Color.LimeGreen,
                TemperatureBand.Warm => Color.Gold,
                TemperatureBand.Hot => Color.Red,
                _ => Color.Gray,
            };
            using var brush = new SolidBrush(color);
            graphics.FillEllipse(brush, 1, 1, 30, 30);

            var label = band == TemperatureBand.Unknown
                ? "--"
                : ((int)Math.Round(temperature!.Value)).ToString();
            using var font = new Font("Segoe UI", band == TemperatureBand.Unknown ? 10f : 12f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var textBrush = new SolidBrush(Color.Black);
            var size = graphics.MeasureString(label, font);
            graphics.DrawString(label, font, textBrush, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Icon.FromHandle(handle);
            return (Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    private static string LevelText(FanLevel level) => level switch
    {
        FanLevel.MaxCooling => "强冷满转",
        FanLevel.DytcPerformance => "DYTC 性能档",
        _ => "EC 自主",
    };

    private static string ModeText(ThermalMode mode) => mode switch
    {
        ThermalMode.ForceMax => "ForceMax",
        ThermalMode.Normal => "Normal",
        _ => "Auto",
    };

    private void OnApplicationExit(object? sender, EventArgs e) => Shutdown();

    private void OnSessionEnding(object? sender, SessionEndingEventArgs e)
    {
        // 先冻结 tick/菜单等后续改档，保证下面的 NORMAL/DYTC 回写不被覆盖；
        // 只置会话结束标志，不置关闭标志——UI 线程仍要能进 Shutdown() 完成清理。
        _shutdown.BeginSessionEnding();

        // SystemEvents.SessionEnding 不保证 UI 线程：这里只做线程无关的硬件兜底（NORMAL/DYTC 回写）。
        // UI 收尾交给 UI 线程的 ApplicationExit/ExitThreadCore（Shutdown 幂等），
        // 避免跨线程 Stop/Close/Dispose 托盘与窗口导致残留或死锁。
        Program.EmergencyRestoreNormal(this);
    }

    protected override void ExitThreadCore()
    {
        Shutdown();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Shutdown();
        }

        base.Dispose(disposing);
    }

    /// <summary>幂等退出：停轮询 → 等遥测 → 关窗口 → ForceMax 回落 Auto → NORMAL → 释放资源。</summary>
    private void Shutdown()
    {
        if (!_shutdown.TryBeginShutdown())
        {
            return;
        }

        try
        {
            _timer.Stop();
            _timer.Dispose();
        }
        catch
        {
            // 定时器可能已释放。
        }

        try
        {
            _runtimeLog.Dispose();
        }
        catch
        {
            // 日志写入器收尾 best-effort。
        }

        try
        {
            SystemEvents.SessionEnding -= OnSessionEnding;
        }
        catch
        {
            // 系统事件不可用时忽略。
        }

        try
        {
            Application.ApplicationExit -= OnApplicationExit;
        }
        catch
        {
            // 同上。
        }

        try
        {
            _telemetryCts.Cancel();
        }
        catch
        {
            // 已取消。
        }

        var telemetryStopped = false;
        try
        {
            telemetryStopped = _telemetryTask.Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // 遥测线程异常由后台自身吞掉，按未停止处理。
            telemetryStopped = false;
        }

        try
        {
            _dashboard?.Close();
        }
        catch
        {
            // 窗口可能已释放。
        }

        try
        {
            _blackout?.Close();
        }
        catch
        {
            // 同上。
        }

        if (_config.Mode == ThermalMode.ForceMax)
        {
            _config.Mode = ThermalMode.Auto;
            TrySave();
        }

        try
        {
            _controller.RestoreDefault();
        }
        catch
        {
            // RestoreDefault 正常不抛；意外异常也不阻塞下面的直连 NORMAL 写。
        }

        // 直连 NORMAL 兜底：退出路径已无法再向用户提示，写入结果只能 best-effort。
        _transport.WriteMaxCooling(false);

        try
        {
            _sleepGuard.Dispose();
        }
        catch (InvalidOperationException)
        {
            // 跨线程（关机/注销）调用线程级 SleepGuard：由进程退出兜底释放。
        }
        catch
        {
            // best-effort。
        }

        // 遥测线程若 2s 内未退出，可能正卡在 LHM 原生读取；此时关 Computer 句柄
        // 会与后台线程竞态（ObjectDisposedException/原生崩溃），交给进程退出回收。
        if (telemetryStopped)
        {
            try
            {
                _lhm.Dispose();
            }
            catch
            {
                // best-effort。
            }

            try
            {
                _hwinfo.Dispose();
            }
            catch
            {
                // best-effort。
            }

            try
            {
                _telemetryCts.Dispose();
            }
            catch
            {
                // best-effort。
            }
        }

        try
        {
            _notifyIcon.Visible = false;
            _notifyIcon.Dispose();
        }
        catch
        {
            // best-effort。
        }

        try
        {
            _menu.Dispose();
        }
        catch
        {
            // best-effort。
        }

        try
        {
            _currentIcon?.Dispose();
        }
        catch
        {
            // best-effort。
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>
    /// 初始 DYTC 档回放包装：<see cref="EnergyDrvFanController"/> 重建（改安全超时）时
    /// 只回放启动时抓到的初始档，不再向设备 GET，避免把已写入的 0x12B001 误记成初始档
    /// 并在退出时写坏用户/BIOS 原始档。其余 IOCTL 原样转发。
    /// </summary>
    private sealed class FixedInitialDytcTransport : IEnergyDrvTransport
    {
        private readonly IEnergyDrvTransport _inner;
        private readonly uint? _initialMode;

        public FixedInitialDytcTransport(IEnergyDrvTransport inner, uint? initialMode)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _initialMode = initialMode;
        }

        public uint ReadMaxCoolingState() => _inner.ReadMaxCoolingState();

        public bool WriteMaxCooling(bool enabled) => _inner.WriteMaxCooling(enabled);

        public uint QueryDytc() => _inner.QueryDytc();

        public bool TryGetDytcPerformance(out uint mode)
        {
            if (_initialMode is { } initial)
            {
                mode = initial;
                return true;
            }

            // 与 EnergyDrvTransport 的契约一致：读不到时 mode 为 0 且返回 false。
            mode = 0;
            return false;
        }

        public bool SetDytcPerformance(uint mode) => _inner.SetDytcPerformance(mode);

        public bool RestoreDytcPerformance(uint? initialMode) => _inner.RestoreDytcPerformance(initialMode);
    }
}

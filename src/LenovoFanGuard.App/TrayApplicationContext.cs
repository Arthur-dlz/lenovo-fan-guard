using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using LenovoFanGuard.Core.Control;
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
    private readonly FallbackTelemetryProvider _telemetry;
    private readonly ExecutionStateSleepGuard _sleepGuard;
    private readonly AutoThermalPolicy _policy;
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
    private readonly object _shutdownGate = new();
    private readonly bool _hasInitialDytc;
    private readonly uint _initialDytcMode;
    private readonly IEnergyDrvTransport _controllerTransport;

    private EnergyDrvFanController _controller;
    private TelemetrySnapshot? _latestSnapshot;
    private int _consecutiveFailures;
    private bool _telemetryFailing;
    private bool _telemetryFellBack;
    private int _pendingTelemetryTransition;
    private bool _shutDown;
    private bool _timeoutNotified;
    private DateTimeOffset _lastPolicyEvaluation = DateTimeOffset.UtcNow;
    private Icon? _currentIcon;
    private int _iconTemperature = int.MinValue;
    private int _iconBucket = -1;
    private DashboardForm? _dashboard;
    private BlackoutScreenForm? _blackout;
    private bool _blackoutTemporarySleepGuard;
    private (string Title, string Text)? _startupNotice;

    public TrayApplicationContext()
    {
        _store = new JsonConfigStore();
        _config = _store.Load();
        Sanitize(_config);

        _transport = new EnergyDrvTransport();
        // 初始 DYTC 档只抓一次：必须在任何 SetLevel(DytcPerformance) 之前。
        // 控制器重建（改安全超时）时若再 GET，会读到我们刚写入的 0x12B001，退出时把
        // 用户/BIOS 原始档写坏；因此用回放初始档的传输包装喂给控制器。
        _hasInitialDytc = _transport.TryGetDytcPerformance(out _initialDytcMode);
        _controllerTransport = new FixedInitialDytcTransport(_transport, _hasInitialDytc, _initialDytcMode);
        _controller = new EnergyDrvFanController(_controllerTransport, maxCoolingSafetyTimeout: _config.ForceMaxTimeout);
        _lhm = new LibreHardwareTelemetryProvider();
        _telemetry = new FallbackTelemetryProvider(_lhm, new SystemTimesTelemetryProvider());
        _sleepGuard = new ExecutionStateSleepGuard();
        _policy = new AutoThermalPolicy(_config);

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
        try
        {
            _controller.RestoreDefault();
        }
        catch
        {
            // 设备缺失/无权限时由 Program 的直连 NORMAL 写兜底。
        }

        try
        {
            _transport.WriteMaxCooling(false);
        }
        catch
        {
            // 同上，best-effort。
        }
    }

    private static void Sanitize(ThermalPolicyConfig config)
    {
        if (!Enum.IsDefined(typeof(ThermalMode), config.Mode))
        {
            config.Mode = ThermalMode.Auto;
        }

        if (config.HighThresholdCelsius is < 75 or > 80)
        {
            config.HighThresholdCelsius = 75;
        }

        if (config.LowThresholdCelsius is < 60 or > 65)
        {
            config.LowThresholdCelsius = 60;
        }

        if (config.LowThresholdCelsius >= config.HighThresholdCelsius)
        {
            config.LowThresholdCelsius = config.HighThresholdCelsius - 1;
        }

        if (config.HighDwellSeconds is < 1 or > 60)
        {
            config.HighDwellSeconds = 3;
        }

        if (config.LowDwellSeconds is < 1 or > 60)
        {
            config.LowDwellSeconds = 5;
        }

        if (config.ForceMaxTimeout < TimeSpan.FromHours(2) || config.ForceMaxTimeout > TimeSpan.FromHours(4))
        {
            config.ForceMaxTimeout = TimeSpan.FromHours(3);
        }

        if (config.CpuUsageThresholdPercent is < 1 or > 100)
        {
            config.CpuUsageThresholdPercent = 85;
        }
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
        _timeout2hItem = CreateTimeoutItem("2 小时", TimeSpan.FromHours(2));
        _timeout3hItem = CreateTimeoutItem("3 小时（默认）", TimeSpan.FromHours(3));
        _timeout4hItem = CreateTimeoutItem("4 小时", TimeSpan.FromHours(4));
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
        if (_shutDown)
        {
            return;
        }

        if (_startupNotice is { } notice)
        {
            _startupNotice = null;
            ShowBalloon(notice.Title, notice.Text, ToolTipIcon.Warning);
        }

        try
        {
            _controller.Tick();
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
        EvaluateAutoPolicy();
        RefreshTray();
        UpdateMenuState();
    }

    private void HandleSafetyTimeout()
    {
        // 先记本地已提示：controller.SetLevel/RestoreDefault 都会清 MaxCoolingTimedOut。
        _timeoutNotified = true;
        _config.Mode = ThermalMode.Auto;
        _policy.Reset();
        _lastPolicyEvaluation = DateTimeOffset.UtcNow;

        try
        {
            _controller.SetLevel(FanLevel.DytcPerformance);
        }
        catch
        {
            try
            {
                _controller.RestoreDefault();
            }
            catch
            {
                // 保持 NORMAL 兜底。
            }
        }

        TrySave();
        UpdateMenuState();
        ShowBalloon(
            "强冷安全超时",
            "强冷已满安全时限，已自动回落自动温控（DYTC 性能档）。如需继续强冷请重新选择 ForceMax。",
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
        _telemetryFellBack = true;
        _timeoutNotified = false;
        _policy.Reset();
        _lastPolicyEvaluation = DateTimeOffset.UtcNow;
        try
        {
            _controller.SetLevel(FanLevel.DytcPerformance);
        }
        catch
        {
            try
            {
                _controller.RestoreDefault();
            }
            catch
            {
                // NORMAL 兜底。
            }
        }

        TrySave();
        UpdateMenuState();
        return "已回落安全策略（DYTC 性能档），请检查管理员权限或 LibreHardwareMonitor 可用性。";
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
            ApplyModeLevel(mode);
        }
        catch (Exception ex)
        {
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
        // 先建好新控制器并在局部变量上切档，全部成功后才替换字段；
        // 中途失败则旧控制器（含当前档位与续保）原样保留，不出现“控制器已换、配置未换”的撕裂。
        EnergyDrvFanController newController;
        try
        {
            newController = new EnergyDrvFanController(_controllerTransport, maxCoolingSafetyTimeout: timeout);
            ApplyModeLevel(newController, _config.Mode);
        }
        catch (Exception ex)
        {
            ShowBalloon("强冷超时设置失败", ex.Message, ToolTipIcon.Error);
            return;
        }

        _controller = newController;
        _config.ForceMaxTimeout = timeout;
        _timeoutNotified = false;
        _policy.Reset();
        _lastPolicyEvaluation = DateTimeOffset.UtcNow;
        TrySave();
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
        if (_shutDown || _startupTaskBusy || _startupTaskQueryInFlight)
        {
            return;
        }

        _startupTaskQueryInFlight = true;
        try
        {
            var registered = await Task.Run(StartupTaskHelper.IsRegistered);
            if (_shutDown || _startupTaskBusy)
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
        if (_shutDown)
        {
            return;
        }

        _startupTaskBusy = true;
        _startupTaskItem.Enabled = false;
        try
        {
            var result = await Task.Run(StartupTaskHelper.Toggle);
            if (_shutDown)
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
            if (!_shutDown)
            {
                ShowBalloon("开机静默自启设置失败", ex.Message, ToolTipIcon.Error);
            }
        }
        finally
        {
            _startupTaskBusy = false;
            if (!_shutDown)
            {
                _startupTaskItem.Enabled = true;
            }
        }
    }

    private void ShowDashboard()
    {
        if (_dashboard is { IsDisposed: false })
        {
            _dashboard.Activate();
            return;
        }

        var form = new DashboardForm(BuildDashboardData, _config, OnDashboardConfigChanged);
        _dashboard = form;
        form.FormClosed += (_, _) => _dashboard = null;
        form.Show();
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
            _timeoutNotified);
    }

    /// <summary>
    /// 仪表盘阈值变更回调：先按与启动相同的规则 Sanitize（含范围钳制与低&lt;高），
    /// 再清空策略累计让新阈值下一拍立即生效，最后持久化；返回是否保存成功。
    /// </summary>
    private bool OnDashboardConfigChanged()
    {
        Sanitize(_config);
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
                temperature = EffectiveTemperature(snapshot);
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
        _timeout2hItem.Checked = _config.ForceMaxTimeout == TimeSpan.FromHours(2);
        _timeout3hItem.Checked = _config.ForceMaxTimeout == TimeSpan.FromHours(3);
        _timeout4hItem.Checked = _config.ForceMaxTimeout == TimeSpan.FromHours(4);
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

    private static double? EffectiveTemperature(TelemetrySnapshot snapshot)
    {
        var package = snapshot.CpuPackageTemperatureCelsius;
        var maxCore = snapshot.MaxCoreTemperatureCelsius;
        if (package is null)
        {
            return maxCore;
        }

        if (maxCore is null)
        {
            return package;
        }

        return Math.Max(package.Value, maxCore.Value);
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
        lock (_shutdownGate)
        {
            if (_shutDown)
            {
                return;
            }

            _shutDown = true;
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
            // NORMAL 直连兜底在下一行。
        }

        try
        {
            _transport.WriteMaxCooling(false);
        }
        catch
        {
            // 设备缺失/无权限时无法兜底。
        }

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
        private readonly bool _hasInitial;
        private readonly uint _initialMode;

        public FixedInitialDytcTransport(IEnergyDrvTransport inner, bool hasInitial, uint initialMode)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _hasInitial = hasInitial;
            _initialMode = initialMode;
        }

        public uint ReadMaxCoolingState() => _inner.ReadMaxCoolingState();

        public void WriteMaxCooling(bool enabled) => _inner.WriteMaxCooling(enabled);

        public uint QueryDytc() => _inner.QueryDytc();

        public bool TryGetDytcPerformance(out uint mode)
        {
            // 与 EnergyDrvTransport 的契约一致：读不到时 mode 为 0 且返回 false。
            mode = _hasInitial ? _initialMode : 0u;
            return _hasInitial;
        }

        public void SetDytcPerformance(uint mode) => _inner.SetDytcPerformance(mode);

        public void RestoreDytcPerformance(uint initialMode) => _inner.RestoreDytcPerformance(initialMode);
    }
}

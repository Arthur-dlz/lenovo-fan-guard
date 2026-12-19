using LenovoFanGuard.Core.Control;
using LenovoFanGuard.Core.Hardware;
using LenovoFanGuard.Core.Power;
using LenovoFanGuard.Core.Telemetry;

namespace LenovoFanGuard.App;

/// <summary>仪表盘一帧数据：遥测快照 + 模式/档位/强冷剩余 + 配置与降级状态。</summary>
internal sealed record DashboardData(
    TelemetrySnapshot? Snapshot,
    ThermalMode Mode,
    FanLevel Level,
    TimeSpan? RemainingMaxCooling,
    TimeSpan ForceMaxTimeout,
    bool TelemetryFailing,
    bool TelemetryFallenBack,
    bool TimeoutNotified,
    string? ProbeError,
    ProbeDiagnosticState DiagnosticState = ProbeDiagnosticState.Ok,
    bool SleepGuardActive = false,
    bool BlackoutTemporarySleepGuard = false,
    bool SleepGuardConfigEnabled = false,
    bool BlackoutActive = false);

/// <summary>
/// 仪表盘：顶部快捷控制与护航（三模式切换 + 后台挂机护航开关 + S0 风险提示），
/// 中部实时数据（封装温度/最高核心/功耗/占用/降频/档位/强冷剩余/来源），
/// 底部阈值设置（高温/低温/迟滞/CPU 占用阈值）。数据只读托盘快照，绝不直接读硬件；
/// 阈值改动写共享 <see cref="ThermalPolicyConfig"/> 后由托盘回调 ThermalPolicyConfigSanitizer.Sanitize+Save，
/// 再从配置回填控件，保证界面显示与实际生效值一致。
/// </summary>
internal sealed class DashboardForm : Form
{
    private readonly Func<DashboardData> _dataProvider;
    private readonly ThermalPolicyConfig _config;
    private readonly Func<bool> _applyConfig;
    private readonly Func<ThermalMode, bool> _setMode;
    private readonly Action _toggleSleepGuard;
    private readonly Action _openLogDirectory;
    private readonly Action _openPawnIoUrl;
    private readonly System.Windows.Forms.Timer _refreshTimer;
    private readonly Dictionary<string, Label> _valueLabels = new();
    private readonly Dictionary<ThermalMode, Button> _modeButtons = new();
    private Font _modeFontRegular = null!;
    private Font _modeFontBold = null!;
    private Icon? _formIcon;
    private CheckBox _sleepGuardToggle = null!;
    private Label _sleepGuardBanner = null!;
    private LinkLabel _pawnIoLink = null!;
    private NumericUpDown _highTemperature = null!;
    private NumericUpDown _lowTemperature = null!;
    private NumericUpDown _highDwell = null!;
    private NumericUpDown _lowDwell = null!;
    private NumericUpDown _cpuThreshold = null!;
    private Label _saveStatus = null!;

    private bool _syncing;

    public DashboardForm(
        Func<DashboardData> dataProvider,
        ThermalPolicyConfig config,
        Func<bool> applyConfig,
        Func<ThermalMode, bool> setMode,
        Action toggleSleepGuard,
        Action openLogDirectory,
        Action openPawnIoUrl)
    {
        ArgumentNullException.ThrowIfNull(dataProvider);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(applyConfig);
        ArgumentNullException.ThrowIfNull(setMode);
        ArgumentNullException.ThrowIfNull(toggleSleepGuard);
        ArgumentNullException.ThrowIfNull(openLogDirectory);
        ArgumentNullException.ThrowIfNull(openPawnIoUrl);

        _dataProvider = dataProvider;
        _config = config;
        _applyConfig = applyConfig;
        _setMode = setMode;
        _toggleSleepGuard = toggleSleepGuard;
        _openLogDirectory = openLogDirectory;
        _openPawnIoUrl = openPawnIoUrl;

        Text = "LenovoFanGuard 仪表盘";
        try
        {
            using var associated = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Application.ExecutablePath);
            if (associated is not null)
            {
                _formIcon = (Icon)associated.Clone();
                Icon = _formIcon;
            }
        }
        catch
        {
            // 图标读取失败不影响仪表盘正常显示。
        }
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = true;
        // t15/t16：为快捷控制与护航、诊断提示及后续 t17 面板预留可调窗口尺寸与根容器 AutoScroll。
        // 三面板均 AutoSize，默认尺寸一次完整展示所有行且无内层裁切/双滚动条。
        ClientSize = new Size(740, 840);
        MinimumSize = new Size(600, 560);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12),
            AutoScroll = true,
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        root.Controls.Add(BuildQuickControlPanel(), 0, 0);
        root.Controls.Add(BuildDataPanel(), 0, 1);
        root.Controls.Add(BuildSettingsPanel(), 0, 2);
        Controls.Add(root);

        SyncFromConfig();
        RefreshData();

        _refreshTimer = new System.Windows.Forms.Timer { Interval = 1000 };
        _refreshTimer.Tick += (_, _) => RefreshData();
        _refreshTimer.Start();
    }

    private Control BuildQuickControlPanel()
    {
        _modeFontRegular = new Font("Segoe UI", 9f, FontStyle.Regular);
        _modeFontBold = new Font("Segoe UI", 9f, FontStyle.Bold);

        var group = new GroupBox
        {
            Text = "快捷控制与护航",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 8),
        };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 4,
            Padding = new Padding(10, 6, 10, 8),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var modeTitle = new Label
        {
            Text = "模式快捷切换",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 12, 4),
            Font = _modeFontRegular,
        };
        var modeFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            WrapContents = true,
            Margin = new Padding(0),
        };
        AddModeButton(modeFlow, ThermalMode.Auto, "自动温控（Auto）");
        AddModeButton(modeFlow, ThermalMode.ForceMax, "锁死强冷（ForceMax）");
        AddModeButton(modeFlow, ThermalMode.Normal, "EC 自主（Normal）");

        grid.Controls.Add(modeTitle, 0, 0);
        grid.Controls.Add(modeFlow, 1, 0);

        var guardTitle = new Label
        {
            Text = "后台挂机护航",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 6, 12, 4),
            Font = _modeFontRegular,
        };
        _sleepGuardToggle = new CheckBox
        {
            Text = "保持屏幕常亮（ES_DISPLAY_REQUIRED，防息屏进入 S0）",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 0, 2),
            Font = _modeFontBold,
        };
        _sleepGuardToggle.CheckedChanged += OnSleepGuardToggled;

        grid.Controls.Add(guardTitle, 0, 1);
        grid.Controls.Add(_sleepGuardToggle, 1, 1);

        _sleepGuardBanner = new Label
        {
            Text = "—",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 4, 0, 0),
            Font = _modeFontBold,
            ForeColor = Color.DimGray,
        };
        grid.Controls.Add(_sleepGuardBanner, 0, 2);
        grid.SetColumnSpan(_sleepGuardBanner, 2);

        var logTitle = new Label
        {
            Text = "运行日志",
            AutoSize = true,
            Anchor = AnchorStyles.Top | AnchorStyles.Left,
            Margin = new Padding(0, 8, 12, 2),
            Font = _modeFontRegular,
        };
        var logFlow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            WrapContents = true,
            Margin = new Padding(0, 4, 0, 0),
        };
        var openLogButton = new Button
        {
            Text = "打开日志目录",
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 10, 0),
            Font = _modeFontRegular,
        };
        openLogButton.Click += (_, _) => _openLogDirectory();
        var logNote = new Label
        {
            Text = "JSONL 自动轮转；降频“否”仅表示传感器未上报 >0",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 0, 0),
            Font = _modeFontRegular,
            ForeColor = Color.DimGray,
        };
        logFlow.Controls.Add(openLogButton);
        logFlow.Controls.Add(logNote);
        grid.Controls.Add(logTitle, 0, 3);
        grid.Controls.Add(logFlow, 1, 3);

        group.Controls.Add(grid);
        return group;
    }

    private void AddModeButton(FlowLayoutPanel panel, ThermalMode mode, string text)
    {
        var button = new Button
        {
            Text = text,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(120, 28),
            Margin = new Padding(0, 0, 8, 2),
            FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false,
            Font = _modeFontRegular,
        };
        button.FlatAppearance.BorderSize = 1;
        button.Click += (_, _) =>
        {
            if (_syncing)
            {
                return;
            }

            _setMode(mode);
            RefreshData();
        };
        _modeButtons[mode] = button;
        panel.Controls.Add(button);
    }

    private void OnSleepGuardToggled(object? sender, EventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _toggleSleepGuard();
        RefreshData();
    }

    private Control BuildDataPanel()
    {
        var group = new GroupBox
        {
            Text = "实时数据",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 8),
        };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Padding = new Padding(10, 8, 10, 10),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58f));

        AddDataRow(grid, "封装温度", "package");
        AddDataRow(grid, "最高核心温度", "coreMax");
        AddDataRow(grid, "封装功耗", "power");
        AddDataRow(grid, "CPU 占用", "usage");
        AddDataRow(grid, "降频标志", "throttling");
        AddDataRow(grid, "当前档位", "level");
        AddDataRow(grid, "模式", "mode");
        AddDataRow(grid, "强冷剩余", "remaining");
        AddDataRow(grid, "安全超时", "timeout");
        AddDataRow(grid, "数据来源", "source");
        AddDataRow(grid, "传感器状态", "sensor");
        AddProbeHintRow(grid);
        AddDataRow(grid, "强冷超时提示", "timeoutNotified");

        group.Controls.Add(grid);
        return group;
    }

    private void AddDataRow(TableLayoutPanel grid, string title, string key)
    {
        var row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = title,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 9f),
        };
        var valueLabel = new Label
        {
            Text = "—",
            Dock = DockStyle.Fill,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Consolas", 10f),
        };

        grid.Controls.Add(titleLabel, 0, row);
        grid.Controls.Add(valueLabel, 1, row);
        _valueLabels[key] = valueLabel;
    }

    private void AddProbeHintRow(TableLayoutPanel grid)
    {
        var row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var titleLabel = new Label
        {
            Text = "诊断提示",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 9f),
        };

        var container = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
        };
        container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        container.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        container.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var valueLabel = new Label
        {
            Text = "—",
            Dock = DockStyle.Fill,
            AutoSize = true,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Consolas", 10f),
            Margin = Padding.Empty,
        };
        _pawnIoLink = new LinkLabel
        {
            Text = $"打开 PawnIO 官网下载（{TelemetryStatusText.PawnIoOfficialUrl}）",
            Dock = DockStyle.Fill,
            AutoSize = true,
            Visible = false,
            Font = new Font("Segoe UI", 9f),
            Margin = new Padding(0, 2, 0, 0),
        };
        _pawnIoLink.LinkClicked += (_, _) => _openPawnIoUrl();

        container.Controls.Add(valueLabel, 0, 0);
        container.Controls.Add(_pawnIoLink, 0, 1);

        grid.Controls.Add(titleLabel, 0, row);
        grid.Controls.Add(container, 1, row);
        _valueLabels["probeHint"] = valueLabel;
    }

    private Control BuildSettingsPanel()
    {
        var group = new GroupBox
        {
            Text = "阈值设置（修改即生效并保存）",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = new Padding(0, 0, 0, 4),
        };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            Padding = new Padding(10, 8, 10, 18),
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110f));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60f));

        _highTemperature = CreateNumber(
            ThermalPolicyConfigSanitizer.MinHighThresholdCelsius,
            ThermalPolicyConfigSanitizer.MaxHighThresholdCelsius,
            _config.HighThresholdCelsius);
        _lowTemperature = CreateNumber(
            ThermalPolicyConfigSanitizer.MinLowThresholdCelsius,
            ThermalPolicyConfigSanitizer.MaxLowThresholdCelsius,
            _config.LowThresholdCelsius);
        _highDwell = CreateNumber(
            ThermalPolicyConfigSanitizer.MinDwellSeconds,
            ThermalPolicyConfigSanitizer.MaxDwellSeconds,
            _config.HighDwellSeconds);
        _lowDwell = CreateNumber(
            ThermalPolicyConfigSanitizer.MinDwellSeconds,
            ThermalPolicyConfigSanitizer.MaxDwellSeconds,
            _config.LowDwellSeconds);
        _cpuThreshold = CreateNumber(
            ThermalPolicyConfigSanitizer.MinCpuThresholdPercent,
            ThermalPolicyConfigSanitizer.MaxCpuThresholdPercent,
            _config.CpuUsageThresholdPercent);

        AddSettingRow(grid, "高温触发阈值（°C）", _highTemperature,
            $"{ThermalPolicyConfigSanitizer.MinHighThresholdCelsius}–{ThermalPolicyConfigSanitizer.MaxHighThresholdCelsius}；≥ 该值累计迟滞后切强冷");
        AddSettingRow(grid, "低温回落阈值（°C）", _lowTemperature,
            $"{ThermalPolicyConfigSanitizer.MinLowThresholdCelsius}–{ThermalPolicyConfigSanitizer.MaxLowThresholdCelsius}；≤ 该值累计迟滞后回落 DYTC");
        AddSettingRow(grid, "高温迟滞（秒）", _highDwell,
            $"{ThermalPolicyConfigSanitizer.MinDwellSeconds}–{ThermalPolicyConfigSanitizer.MaxDwellSeconds}；默认 {ThermalPolicyConfigSanitizer.DefaultHighDwellSeconds}");
        AddSettingRow(grid, "低温迟滞（秒）", _lowDwell,
            $"{ThermalPolicyConfigSanitizer.MinDwellSeconds}–{ThermalPolicyConfigSanitizer.MaxDwellSeconds}；默认 {ThermalPolicyConfigSanitizer.DefaultLowDwellSeconds}");
        AddSettingRow(grid, "CPU 占用阈值（%）", _cpuThreshold,
            $"{ThermalPolicyConfigSanitizer.MinCpuThresholdPercent}–{ThermalPolicyConfigSanitizer.MaxCpuThresholdPercent}；无温度时按占用判断");

        // B-1：状态行此前只 RowCount++ 未加 RowStyle，被 60/40 分栏裁切——补 AutoSize 行样式。
        var statusRow = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _saveStatus = new Label
        {
            Text = "尚未修改",
            AutoSize = true,
            Dock = DockStyle.Fill,
            Margin = new Padding(3, 6, 3, 6),
            TextAlign = ContentAlignment.MiddleLeft,
            Font = new Font("Segoe UI", 9f),
            ForeColor = Color.DimGray,
        };
        grid.Controls.Add(_saveStatus, 0, statusRow);
        grid.SetColumnSpan(_saveStatus, 3);

        group.Controls.Add(grid);
        return group;
    }

    private NumericUpDown CreateNumber(int minimum, int maximum, int value)
    {
        var input = new NumericUpDown
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(value, minimum, maximum),
            Width = 90,
            Anchor = AnchorStyles.Left,
        };
        input.ValueChanged += OnSettingChanged;
        return input;
    }

    private static void AddSettingRow(
        TableLayoutPanel grid,
        string title,
        NumericUpDown input,
        string hint)
    {
        var row = grid.RowCount++;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        grid.Controls.Add(
            new Label
            {
                Text = title,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 9f),
            },
            0,
            row);
        grid.Controls.Add(input, 1, row);
        grid.Controls.Add(
            new Label
            {
                Text = hint,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Segoe UI", 8f),
                ForeColor = Color.DimGray,
            },
            2,
            row);
    }

    private void OnSettingChanged(object? sender, EventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        // 直接写共享配置实例；托盘回调负责 ThermalPolicyConfigSanitizer.Sanitize（含低<高跨字段）与持久化。
        _config.HighThresholdCelsius = (int)_highTemperature.Value;
        _config.LowThresholdCelsius = (int)_lowTemperature.Value;
        _config.HighDwellSeconds = (int)_highDwell.Value;
        _config.LowDwellSeconds = (int)_lowDwell.Value;
        _config.CpuUsageThresholdPercent = (int)_cpuThreshold.Value;

        var saved = _applyConfig();
        SyncFromConfig();
        _saveStatus.Text = saved ? "已应用并保存" : "已应用，但保存失败（详见托盘提示）";
        _saveStatus.ForeColor = saved ? Color.ForestGreen : Color.Firebrick;
    }

    /// <summary>从共享配置回填控件，吸收 ThermalPolicyConfigSanitizer 的钳制/默认值，避免界面与生效值分叉。</summary>
    private void SyncFromConfig()
    {
        _syncing = true;
        try
        {
            _highTemperature.Value = Math.Clamp(
                _config.HighThresholdCelsius,
                ThermalPolicyConfigSanitizer.MinHighThresholdCelsius,
                ThermalPolicyConfigSanitizer.MaxHighThresholdCelsius);
            _lowTemperature.Value = Math.Clamp(
                _config.LowThresholdCelsius,
                ThermalPolicyConfigSanitizer.MinLowThresholdCelsius,
                ThermalPolicyConfigSanitizer.MaxLowThresholdCelsius);
            _highDwell.Value = Math.Clamp(
                _config.HighDwellSeconds,
                ThermalPolicyConfigSanitizer.MinDwellSeconds,
                ThermalPolicyConfigSanitizer.MaxDwellSeconds);
            _lowDwell.Value = Math.Clamp(
                _config.LowDwellSeconds,
                ThermalPolicyConfigSanitizer.MinDwellSeconds,
                ThermalPolicyConfigSanitizer.MaxDwellSeconds);
            _cpuThreshold.Value = Math.Clamp(
                _config.CpuUsageThresholdPercent,
                ThermalPolicyConfigSanitizer.MinCpuThresholdPercent,
                ThermalPolicyConfigSanitizer.MaxCpuThresholdPercent);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RefreshData()
    {
        DashboardData data;
        try
        {
            data = _dataProvider();
        }
        catch
        {
            // 瞬时取数异常保持上一帧，不把仪表盘刷新升级成全局异常。
            return;
        }

        ApplyData(data);
    }

    private void ApplyData(DashboardData data)
    {
        var snapshot = data.Snapshot;
        if (snapshot is null)
        {
            SetValue("package", "尚无可信快照（采样基线中）");
            SetValue("coreMax", "—");
            SetValue("power", "—");
            SetValue("usage", "—");
            SetValue("throttling", "—");
            SetValue("source", "—");
        }
        else
        {
            SetValue("package", FormatTemperature(snapshot.CpuPackageTemperatureCelsius));
            SetValue("coreMax", FormatTemperature(snapshot.MaxCoreTemperatureCelsius));
            SetValue("power", FormatWatts(snapshot.PackagePowerWatts));
            SetValue("usage", FormatPercent(snapshot.CpuUsagePercent));
            SetValue("throttling", snapshot.IsThermalThrottling ? "是" : "否");
            SetValue("source", TelemetryStatusText.SourceDisplay(snapshot.Source));
        }

        SetValue("level", LevelText(data.Level));
        SetValue("mode", ModeText(data.Mode));
        SetValue("remaining", FormatRemaining(data.RemainingMaxCooling));
        SetValue("timeout", $"{data.ForceMaxTimeout.TotalHours:0} 小时");
        // C-1：假『正常』文案下沉 Core/TelemetryStatusText——温度不可用但占用率兜底可用
        // 禁止显示『正常』；LHM 连续失败两分支既有文案一字不改（notCovered：纯 UI 排版不可测）。
        SetValue("sensor", TelemetryStatusText.SensorStatus(
            data.TelemetryFailing, data.TelemetryFallenBack, snapshot, data.ProbeError));
        var probeGuidance = snapshot?.EffectiveTemperatureCelsius is not null
                            && snapshot.Source == TelemetrySource.HwInfo
            ? "当前由 HWiNFO64 共享内存兜底提供温度（LHM 未提供有效温度）。"
            : TelemetryStatusText.FormatProbeGuidance(data.DiagnosticState, data.ProbeError);
        SetValue("probeHint", string.IsNullOrEmpty(probeGuidance) ? "无" : probeGuidance);
        _pawnIoLink.Visible = TelemetryStatusText.ShouldPromptPawnIoMissing(
            data.DiagnosticState, snapshot, suppressed: false);
        SetValue("timeoutNotified", data.TimeoutNotified ? "已提示" : "未触发");

        SyncQuickControls(data);
    }

    private void SyncQuickControls(DashboardData data)
    {
        _syncing = true;
        try
        {
            foreach (var (mode, button) in _modeButtons)
            {
                var active = mode == data.Mode;
                button.BackColor = active ? Color.SteelBlue : SystemColors.Control;
                button.ForeColor = active ? Color.White : SystemColors.ControlText;
                button.FlatAppearance.BorderColor = active ? Color.SteelBlue : Color.Silver;
                var targetFont = active ? _modeFontBold : _modeFontRegular;
                if (!ReferenceEquals(button.Font, targetFont))
                {
                    button.Font = targetFont;
                }
            }

            _sleepGuardToggle.Checked = data.SleepGuardActive;
            _sleepGuardToggle.Enabled = !data.BlackoutTemporarySleepGuard && !data.BlackoutActive;

            _sleepGuardBanner.Text = SleepGuardStatusText.Format(
                isActive: data.SleepGuardActive,
                isBlackoutTemporary: data.BlackoutTemporarySleepGuard,
                configEnabled: data.SleepGuardConfigEnabled);
            if (SleepGuardStatusText.IsWarning(data.SleepGuardActive))
            {
                _sleepGuardBanner.ForeColor = data.SleepGuardConfigEnabled
                    ? Color.Firebrick
                    : Color.DarkOrange;
            }
            else
            {
                _sleepGuardBanner.ForeColor = data.BlackoutTemporarySleepGuard
                    ? Color.DimGray
                    : Color.DarkGreen;
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SetValue(string key, string text)
    {
        if (_valueLabels.TryGetValue(key, out var label))
        {
            label.Text = text;
        }
    }

    private static string FormatRemaining(TimeSpan? remaining)
    {
        if (remaining is not { } value)
        {
            return "—（非强冷）";
        }

        if (value <= TimeSpan.Zero)
        {
            return "即将超时";
        }

        return $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    private static string FormatTemperature(double? value)
        => value is { } celsius && double.IsFinite(celsius) ? $"{celsius:0.0} °C" : "n/a";

    private static string FormatWatts(double? value)
        => value is { } watts && double.IsFinite(watts) ? $"{watts:0.0} W" : "n/a";

    private static string FormatPercent(double? value)
        => value is { } percent && double.IsFinite(percent) ? $"{percent:0.0} %" : "n/a";

    private static string LevelText(FanLevel level) => level switch
    {
        FanLevel.MaxCooling => "强冷满转",
        FanLevel.DytcPerformance => "DYTC 性能档",
        _ => "EC 自主",
    };

    private static string ModeText(ThermalMode mode) => mode switch
    {
        ThermalMode.ForceMax => "锁死强冷（ForceMax）",
        ThermalMode.Normal => "EC 自主（Normal）",
        _ => "自动温控（Auto）",
    };

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _refreshTimer.Stop();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _refreshTimer.Stop();
            _refreshTimer.Dispose();
        }

        base.Dispose(disposing);

        if (disposing)
        {
            _modeFontRegular?.Dispose();
            _modeFontBold?.Dispose();
            _formIcon?.Dispose();
            _formIcon = null;
        }
    }
}

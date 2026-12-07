# LenovoFanGuard — 实施与可持续发展计划

> **实机实测补充约束优先**：`docs/实机实测补充约束-2026-12-06.md` 是实机实测结论，与本蓝图冲突处**一律以它为准**（8.95s/30s 保活、DYTC 三级分级为 v1.0 一等公民、低温回落 DYTC 性能档、强冷限时默认 3h、S0 必须带 `ES_DISPLAY_REQUIRED`、无管理员时 `GetSystemTimes` 降级）。本蓝图正文已按该约束修正，但实现时仍应直接对照补充约束。

> 目标：打造一个轻量、安全、可测试、可长期演进的 Windows 硬件温控与风扇守护工具（独立仓库），解决联想笔记本（首测机型：`Lenovo V15 G4 IRH / i5-13420H`）在 S0 Modern Standby 下**息屏跑后台任务导致风扇停转与过热降频**的核心痛点。

---

## 1. 背景与已验证的硬件事实

前期本机实测已确认以下底层能力（无需猜 EC 寄存器）：

| 验证项 | 实测结论 |
|---|---|
| **风扇强冷接口 (`\\.\EnergyDrv`)** | `IOCTL 0x831020C0` 写入 `{6, 1, 1}` 切强冷、`{6, 1, 0}` 恢复默认；`IOCTL 0x831020C4` 读入 `14` 返回状态（实测 `133` = 正常，`3` = 全速）。**无需管理员即可调用，零卡死。** |
| **强冷保活机制** | 联想固件自带除尘/强冷模式约 ~9 秒自动回落，需每 `8.95s` 刷新一次（`NORMAL → FAST`）维持持续满转（实机实测值，见补充约束 §2）。 |
| **DYTC 性能档位 (`0x8310213C`)** | 查询返回有效值 `0x50000101`；按补充约束升级为 **v1.0 一等公民**：自动模式常驻 DYTC 官方性能档（每 30s 续保），`Fn+Q` 三档（野兽/智能/节能）软切作为后续扩展。 |
| **温度读取边界** | 普通权限仅能读到 ACPI 主板热区（`\_tz.tz00 ≈ 27.9°C`，不反映 CPU 核心温度）；需通过 `LibreHardwareMonitorLib`（管理员权限）获取真实的 CPU Package/Core 温度、功耗（W）、频率与降频标志。 |
| **息屏停转根因** | 本机启用 S0 低电量待机 + `Intel IPF/DTT`；插电 5 分钟息屏触发“离开/低噪”热策略，电池 3 分钟进入被动散热+睡眠。 |
| **本机运行环境** | 已安装 `.NET 10.0.15 WindowsDesktop Runtime`；开发前需通过 `winget` 安装对应 `.NET SDK`（`Microsoft.DotNet.SDK.10` 或 `.NET 8`）。 |

---

## 2. 技术选型与仓库可持续化设计

### 技术栈
- **语言与框架**：C# / `.NET 10`（WinForms 托盘 + 轻量原生弹窗面板），零 Electron/WebView 重依赖，常驻内存 `< 30 MB`。
- **硬件传感器**：`LibreHardwareMonitorLib`（NuGet 官方维护，支持 Intel 13th Gen MSR 温度/功耗/降频读取）。
- **测试框架**：`xUnit`（核心温控状态机、保活调度、配置读写 100% 脱离硬件可单测）。
- **分发方式**：支持本机轻量运行 & GitHub Actions 自动打包 `win-x64` 单文件 `.exe` Release。

### 仓库目录结构（推荐仓库名：`lenovo-fan-guard`）

```text
lenovo-fan-guard/
├── README.md                          # 中英文简介、支持机型矩阵、快速上手、安全说明
├── LICENSE                            # MIT
├── .gitignore
├── .github/
│   └── workflows/
│       └── ci.yml                     # 自动 build + dotnet test + tag 发布单文件 exe
├── docs/
│   ├── HARDWARE-PROTOCOL.md           # EnergyDrv IOCTL 协议与 V15 G4 IRH 实测记录
│   └── ADR/
│       ├── 001-energy-drv-over-ec.md  # 为何走 EnergyDrv 而非直写 EC 寄存器
│       └── 002-dotnet-winforms.md     # 为何选 .NET WinForms + LibreHardwareMonitorLib
├── src/
│   ├── LenovoFanGuard.Core/           # 纯业务逻辑与抽象层（无 UI 依赖，可单测）
│   │   ├── Hardware/
│   │   │   ├── IFanController.cs
│   │   │   ├── IEnergyDrvTransport.cs
│   │   │   └── EnergyDrvFanController.cs   # IOCTL 封装 + 8.95s 强冷保活 + 退出安全回落
│   │   ├── Telemetry/
│   │   │   ├── ITelemetryProvider.cs
│   │   │   ├── TelemetrySnapshot.cs        # CPU 温度 / 功耗 / 占用 / 降频状态
│   │   │   └── LibreHardwareTelemetryProvider.cs
│   │   ├── Power/
│   │   │   ├── ISleepGuard.cs
│   │   │   └── ExecutionStateSleepGuard.cs # SetThreadExecutionState 防 S0 休眠/降速
│   │   ├── Control/
│   │   │   ├── ThermalPolicyConfig.cs      # 高/低阈值、模式、挂机护航配置
│   │   │   └── ThermalPolicyEngine.cs      # 带迟滞（Hysteresis）的纯状态机
│   │   └── Persistence/
│   │       └── JsonConfigStore.cs          # %AppData%\LenovoFanGuard\config.json
│   └── LenovoFanGuard.App/            # Windows 托盘与交互层
│       ├── Program.cs                 # 单实例互斥锁 + UAC 清单 + 异常退出回落 NORMAL
│       ├── TrayApplicationContext.cs  # 动态温度托盘图标 + 右键一键菜单
│       ├── DashboardForm.cs           # 轻量悬浮/点击面板（实时曲线/数据 + 阈值设置）
│       ├── BlackoutScreenForm.cs      # 纯黑护屏层（黑屏省电但不触发系统息屏降速）
│       └── StartupTaskHelper.cs       # 一键注册/移除计划任务（开机管理员静默自启免弹窗）
└── tests/
    └── LenovoFanGuard.Core.Tests/
        ├── ThermalPolicyEngineTests.cs
        ├── EnergyDrvFanControllerTests.cs
        └── JsonConfigStoreTests.cs
```

---

## 3. 核心功能规格（MVP v1.0）

### 3.1 实时硬件监控
- 托盘图标动态显示当前 CPU 温度（如 `62°`），颜色随温度渐变（绿 `<65°C` / 黄 `65–79°C` / 红 `≥80°C`）。
- 悬停或点击弹出紧凑仪表盘：CPU 封装温度、最高核心温度、封装功耗（W）、CPU 占用率、当前风扇档位（`正常` / `强冷满转`）、是否触发 `Thermal Throttling`。

### 3.2 一键风扇调度（3 种模式）
1. **自动温控守护（Auto，默认）**：带迟滞防抖动（默认 `≥75°C` 持续 3 秒切强冷，`≤60°C` 持续 5 秒**回落 DYTC 性能档**（不是 NORMAL）），避免风扇在临界温度反复启停。
2. **锁死强冷满转（Force Max）**：立即切 `FAST` 并启动 `8.95s` 保活循环，适合长时间编译/训练/渲染；必须带安全超时（默认 3h，2–4h 可配），超时自动回落自动温控（见补充约束 §2）。
3. **恢复默认（Normal）**：立即归还联想 EC 自主控制。

### 3.3 后台挂机防息屏停转（核心痛点）
- **一键开启“后台挂机护航”**：
  - 调用 `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)` 阻止系统进入 S0 待机与 Display-Off 低噪降速态。
  - 可选一键**“纯黑护屏”**：在显示器上覆盖全黑无边框顶层窗体（按任意键或移动鼠标退出），既保护屏幕不烧屏/不刺眼，又让 Windows/Intel DTT 保持“亮屏主动散热”状态。

### 3.4 安全兜底（防卡死 / 防失控）
- 正常退出、系统关机/注销、或未捕获异常时，**强制发送 `NORMAL (0)`** 归还风扇控制权。
- 传感器读取失败或连续异常时，自动回落安全策略并在托盘提示，不死锁、不阻塞 UI 线程。

---

## 4. 分阶段实施路线（对标 `/ask-matt` 主流程）

| 阶段 | 内容 | 验收标准 |
|---|---|---|
| **Phase 0：环境与新仓库初始化** | 用户创建新仓库 → 安装 `.NET 10 SDK` → 搭建 Solution、`docs/`、`ADR`、`.gitignore`、`CI` | `dotnet build` 与 `dotnet test` 绿灯 |
| **Phase 1：Core 核心层（TDD）** | 先写单测再实现 `ThermalPolicyEngine`、`EnergyDrvFanController`（含 Mock 传输层）、`JsonConfigStore`、`ExecutionStateSleepGuard` | 全部核心单测通过，覆盖迟滞切换、8.95s 保活、异常回落 |
| **Phase 2：硬件与传感器集成** | 接入真实 `\\.\EnergyDrv` 与 `LibreHardwareMonitorLib`，做 CLI 实机验证 | 实机读取真实 CPU 温度与功耗，模拟升温触发强冷并自动恢复 |
| **Phase 3：托盘 UI 与纯黑护屏** | 完成 `TrayApplicationContext`、`DashboardForm`、`BlackoutScreenForm`、开机静默自启 | 管理员启动流畅、右键一键切换所有模式、后台挂机实测不降频 |
| **Phase 4：CI 与打包发布** | 配置 GitHub Actions 自动测试与单文件发布，补齐 `README.md` 与机型适配清单 | 打 tag 可自动生成可分发 `.exe`，形成长期可维护资产 |

> **v1.1 后续演进预留**：DYTC `Fn+Q` 三档模式软切（DYTC 基础性能档 v1.0 已作为一等公民落地）、电池模式下自动提示/修正被动散热策略、支持更多联想机型社区反馈。

---

## 5. 需要你确认的事项

1. **新仓库路径**：你打算把新仓库建在哪个本地路径（例如 `d:\1-WORK\lenovo-fan-guard`）？建好后告诉我路径即可。
2. **SDK 安装**：本机目前只有 `.NET 10 Runtime`，没有 SDK。Phase 0 时我可以通过 `winget install Microsoft.DotNet.SDK.10` 自动装好，确认没问题？
3. **默认温控阈值**：默认设 **`≥75°C` 开强冷、`≤60°C` 回落 DYTC 性能档**，这个区间符合你的使用习惯吗？（程序里也支持随时修改并保存）

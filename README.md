<p>
  <img src="docs/assets/logo.png" alt="LenovoFanGuard" width="88" align="left" />
</p>

# LenovoFanGuard

<br clear="left" />

轻量、可测试、可长期演进的 Windows 硬件温控与风扇守护工具。首测机型
**Lenovo V15 G4 IRH (83FU) / i5-13420H / Windows 11**，目标场景是 S0 Modern Standby 下
息屏跑后台任务导致风扇停转与过热降频。

## English (short)

A lightweight Windows tray utility that keeps Lenovo laptop fans under control during
S0 modern standby and long background workloads. Built on .NET 10 + WinForms with a
fully testable Core layer.

## 当前状态

v1.0 应用层已落地，v1.1 增量改进（t15–t18）已合入当前分支：

- 三级护轴承：EC 自主（NORMAL）/ DYTC 性能档（`0x0012B001`）/ 强冷满转（FAST + 8.95s 续保）
- 托盘三模式（Auto / ForceMax / Normal）、动态温度图标、仪表盘实时数据与阈值设置
- 纯黑护屏（与挂机护航联动）、开机静默自启（计划任务 `LenovoFanGuard-Autostart`）
- 强冷安全超时（默认 3 小时，可配 2–4 小时）与超时/降级托盘提示
- 退出兜底：正常退出、关机/注销、未捕获异常均强制回落 `NORMAL(0)`；单实例互斥 + UAC 清单
- CI（build + test，`v*` tag 自动发布 win-x64 轻量版单文件 exe）

### v1.1 亮点（t15–t18）

- **PawnIO 诊断与引导（t15）**：`LibreHardwareMonitorLib` 0.9.6 读取真实 CPU 温度依赖 PawnIO 驱动（实测 `namazso.PawnIO` `2.2.0`，可通过 `winget install namazso.PawnIO` 安装）；新增诊断状态 Seam、中文引导文案、CLI 诊断输出与仪表盘可调布局。
- **仪表盘快捷模式与护航提示（t16）**：仪表盘新增显性挂机护航开关、状态风险提示条与模式快捷切换。
- **滚动本地 JSONL 运行日志（t17）**：日志落盘 `%LocalAppData%\LenovoFanGuard\logs`，带 reparse point 防护与托盘/仪表盘「打开日志目录」入口。
- **轻量版默认发布（t18）**：默认改为 framework-dependent 单文件（`--self-contained false`），体积从历史自包含版的 `121,008,974` bytes（~115.4 MiB，`docs/t9-发布验证记录.md`）降至 `5,134,516` bytes（~4.90 MiB，减少 95.76%）。

### 已知缺口（如实标注，不宣称已完成）

- 蓝图 §2 目录树中的 `ThermalPolicyEngine` **已落地并有单测**（`src/LenovoFanGuard.Core/Control/ThermalPolicyEngine.cs`，
  三级状态机 + ForceMax 限时窗口，t1 收口）；但托盘**尚未接线**：App 仍直接用
  `AutoThermalPolicy` + `EnergyDrvFanController`（75/60°C 阈值、3/5s 迟滞、温度缺失按 CPU 占用兜底）。
  **两者语义并不等价**：`ThermalPolicyEngine` 在 3h 窗口耗尽后置 `ForceMaxWindowClosed`
  并永久拒绝重开；托盘的 `EnergyDrvFanController` 每次 `SetLevel(MaxCooling)` 都会重算
  3h deadline（超时后重新选择 ForceMax 可再开一个新窗口）。状态机收编（含窗口关闭语义）
  留待后续。本文档不宣称托盘已跑在 `ThermalPolicyEngine` 上。
- S0 的 Event 506：挂机护航持旗窗口（约 8 分钟）内计数为 0，但「息屏 5+ 分钟」对照实验
  仍未做（见 `docs/t5-实机验证记录.md`、`docs/HARDWARE-PROTOCOL.md` §4）。
- 实机观察到强冷停止续保后固件未按文档「约 9 秒自动回落」（本机基线即 FAST，10s/30s/54s
  复查仍为 FAST），原因待查，不宣称回落已验证（见 `docs/t5-实机验证记录.md`）。
- 托盘/护屏/仪表盘/计划任务等 UI 行为目前以构建 + 评审 + 实机人工冒烟收口，无自动化 UI 测试。

## 快速上手

### 直接使用 Release exe

1. 从 GitHub Releases 下载 `LenovoFanGuard.App.exe`（默认 **轻量版 / framework-dependent** win-x64 单文件，约 4.90 MiB / 5.13 MB，相较历史自包含版 `121,008,974` bytes / ~115.4 MiB 减少 95.76%）。
   - **前置依赖**：目标机需安装 **.NET 10 Windows Desktop Runtime**（开发机实测为 `10.0.16`）。
   - 温度读取建议安装 PawnIO 驱动：`winget install namazso.PawnIO`（开发机实测 `2.2.0`）。
2. 右键「以管理员身份运行」。程序清单要求管理员权限（读取 CPU 温度需要
   LibreHardwareMonitor），每次启动会出现 UAC 确认。
3. 启动后驻留系统托盘：右键菜单可切换 Auto / ForceMax / Normal、开关后台挂机护航、
   打开纯黑护屏与仪表盘、打开运行日志目录（`%LocalAppData%\LenovoFanGuard\logs`）、设置强冷安全超时、
   注册/移除「开机静默自启（管理员）」。
   注册自启要求可执行文件位于管理员目录（如 Program Files）；用户可写目录（如 Downloads
   便携解压）会被拒绝——防止中完整性用户替换 exe 后以管理员令牌运行。
4. 退出请在托盘菜单选择「退出」，程序会把风扇强制回落 `NORMAL(0)`。

### 从源码构建与验证

```bash
dotnet build LenovoFanGuard.sln -c Release
dotnet test LenovoFanGuard.sln -c Release --no-build
```

测试工程只有 `tests/LenovoFanGuard.Core.Tests` 一个（用例数由 `dotnet test` 实测，见 CI 的 Test 步骤与 `docs/t9-发布验证记录.md`）；
它通过 ProjectReference 同时覆盖 CLI 的参数解析与退出码契约（t5 起）。App 的 WinForms 行为
（托盘/护屏/仪表盘/计划任务）没有自动化 UI 测试，`dotnet test LenovoFanGuard.sln` 的实际覆盖
是 Core 层 + CLI 解析，与 CI 的 Test 步骤口径一致。

本地发布默认 win-x64 **轻量版（framework-dependent）** 单文件（产物输出到仓库外构建目录，不入库；命令中的 `-o` 即产物路径）：

```bash
dotnet publish src/LenovoFanGuard.App/LenovoFanGuard.App.csproj \
  -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:PublishTrimmed=false \
  -p:DebugType=None -p:DebugSymbols=false \
  -o D:/3-huancun/lenovo-fan-guard-build/v1.1-lite
```

如需在**未安装 .NET 10 Windows Desktop Runtime** 的机器上独立运行，可改用自包含发布（体积较大，可选加 `-p:EnableCompressionInSingleFile=true` 压缩）：

```bash
dotnet publish src/LenovoFanGuard.App/LenovoFanGuard.App.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:EnableCompressionInSingleFile=true \
  -p:PublishTrimmed=false \
  -p:DebugType=None -p:DebugSymbols=false \
  -o D:/3-huancun/lenovo-fan-guard-build/v1.1-self-contained
```

运行时要求：.NET 10 SDK（开发）/ .NET 10 Windows Desktop Runtime（运行默认轻量版与源码构建版，开发机实测 `10.0.16`）。
`LibreHardwareMonitorLib` 读取真实 CPU 温度/功耗需要管理员权限（及 PawnIO 驱动）；普通权限下自动降级为
`GetSystemTimes` CPU 占用率兜底触发。

### 命令行实机验证工具

`src/LenovoFanGuard.Cli` 是面向实机核验的 CLI（不随 Release 发布）：

```bash
dotnet run --project src/LenovoFanGuard.Cli -- --help
dotnet run --project src/LenovoFanGuard.Cli -- telemetry --samples 5
dotnet run --project src/LenovoFanGuard.Cli -- maxcool-read
dotnet run --project src/LenovoFanGuard.Cli -- dytc-query
dotnet run --project src/LenovoFanGuard.Cli -- dytc-get
dotnet run --project src/LenovoFanGuard.Cli -- flip
dotnet run --project src/LenovoFanGuard.Cli -- max --seconds 30
dotnet run --project src/LenovoFanGuard.Cli -- dytc --seconds 60
dotnet run --project src/LenovoFanGuard.Cli -- levels
dotnet run --project src/LenovoFanGuard.Cli -- sleepguard --minutes 6
```

- 退出码：`0` 成功 / `2` 用法错误 / `3` notCovered（设备缺失、无权限、Win32 失败，或急停中断）/ `1` 意外。
- 所有写档命令带 try/finally 与 Ctrl+C/进程退出兜底回写；仍建议一次只跑一条，先看 `--help`。
- 核查 S0 Event 506 的正确口径：`LogName="System"; ProviderName="Microsoft-Windows-Kernel-Power"; Id=506`。
  CLI `sleepguard` 内联提示已使用同一正确口径（历史上曾把 Provider 名填给 `LogName`，
  见 `docs/t5-实机验证记录.md`）。

## 支持机型

| 机型 | CPU / 系统 | 状态 | 备注 |
|---|---|---|---|
| Lenovo V15 G4 IRH (83FU) | i5-13420H / Windows 11 | 实测机型 | C0/C4 读写、DYTC Query/GET/SET、100–200ms 翻转已实测；8.95s/30s 续保由单测锁常量，实机仅 1s/5s 粒度部分验证；Event 506 持旗 6 分钟零事件但息屏对照 notCovered；固件自动回落异常待查（详见 `docs/t5-实机验证记录.md`） |
| 其他联想机型 | — | 未验证 | 适配矩阵随 `docs/HARDWARE-PROTOCOL.md` 补充，欢迎社区反馈 |

## 安全说明

- **三级分级策略**：常驻 DYTC 性能档（约 70%–85% 开度），高温才切强冷兜底，
  手动锁死强冷带安全超时（默认 **3 小时**，可配 2–4 小时）；禁止 24×7 死锁 100% 强冷。
- **退出兜底**：正常退出、关机/注销、未捕获异常均强制回落 `NORMAL(0)`；启动时读到的
  DYTC 初始档仅抓一次并在退出时写回，读不到则只停续保、不写任何 DYTC 值。
- **S0 坑**：挂机护航必须带 `ES_DISPLAY_REQUIRED` 阻断 Event 506；纯黑护屏只是视觉黑屏，
  打开前会确保护航生效（护航起不来则拒绝进入护屏），不单独阻断 S0。
- **权限与降级**：LHM 无管理员权限时降级 `GetSystemTimes`；传感器连续失败会自动回落
  DYTC 性能档并在托盘提示。

## 文档

- [任务蓝图](docs/任务蓝图-implementation_plan.md)
- [实机实测补充约束（优先）](docs/实机实测补充约束-2026-12-06.md)
- [t5 实机验证记录（EnergyDrv / DYTC / CLI）](docs/t5-实机验证记录.md)
- [硬件协议](docs/HARDWARE-PROTOCOL.md)
- [发布验证记录（t9 自包含基线）](docs/t9-发布验证记录.md)
- [轻量发布验证记录（t18）](docs/t18-轻量发布验证记录.md)
- [ADR 001：EnergyDrv 而非直写 EC](docs/ADR/001-energy-drv-over-ec.md)
- [ADR 002：.NET WinForms + LibreHardwareMonitorLib](docs/ADR/002-dotnet-winforms.md)

## 许可与第三方致谢

本项目采用 MITNC-1.0（MIT + NO CLAUDE）许可协议，详见 [LICENSE](LICENSE)；全部随附运行时依赖、测试依赖及未随附外部组件的完整声明与许可文本见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

感谢以下开源项目与外部组件：

- `LibreHardwareMonitorLib`（MPL-2.0，未修改 NuGet 引用）
- `HidSharp`（Apache-2.0）
- `.NET` 基础库（MIT）
- `Seraksab/Hwinfo.SharedMemory.Net`（MIT，共享内存布局参考）
- 外部可选组件：`PawnIO`（用户自行安装）、`HWiNFO64`（可选共享内存来源）

## License

MITNC-1.0（MIT + NO CLAUDE），见 [LICENSE](LICENSE)。

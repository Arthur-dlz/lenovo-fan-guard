# LenovoFanGuard

轻量、可测试、可长期演进的 Windows 硬件温控与风扇守护工具。首测机型
**Lenovo V15 G4 IRH (83FU) / i5-13420H / Windows 11**，目标场景是 S0 Modern Standby 下
息屏跑后台任务导致风扇停转与过热降频。

## English (short)

A lightweight Windows tray utility that keeps Lenovo laptop fans under control during
S0 modern standby and long background workloads. Built on .NET 10 + WinForms with a
fully testable Core layer.

## 当前状态

v1.0 应用层已落地：

- 三级护轴承：EC 自主（NORMAL）/ DYTC 性能档（`0x0012B001`）/ 强冷满转（FAST + 8.95s 续保）
- 托盘三模式（Auto / ForceMax / Normal）、动态温度图标、仪表盘实时数据与阈值设置
- 纯黑护屏（与挂机护航联动）、开机静默自启（计划任务 `LenovoFanGuard-Autostart`）
- 强冷安全超时（默认 3 小时，可配 2–4 小时）与超时/降级托盘提示
- 退出兜底：正常退出、关机/注销、未捕获异常均强制回落 `NORMAL(0)`；单实例互斥 + UAC 清单
- CI（build + test，`v*` tag 自动发布 win-x64 单文件 exe）

### 已知缺口（如实标注，不宣称已完成）

- 蓝图 §2 目录树中的 `ThermalPolicyEngine.cs` / `ThermalPolicyEngineTests.cs` **尚未落地**（原 t1 未完成）。
  当前自动温控迟滞由 `src/LenovoFanGuard.Core/Control/AutoThermalPolicy.cs` 实现
  （75/60°C 阈值、3/5s 迟滞、温度缺失时按 CPU 占用兜底），对应测试见
  `tests/LenovoFanGuard.Core.Tests/AutoThermalPolicyTests.cs`。本文档不宣称完整 ThermalPolicyEngine 状态机已实现。
- S0 的 Event 506「息屏 5+ 分钟零事件」长时验证仍待补（见 `docs/HARDWARE-PROTOCOL.md`）。
- 托盘/护屏/仪表盘/计划任务等 UI 行为目前以构建 + 评审 + 实机人工冒烟收口，无自动化 UI 测试。

## 快速上手

### 直接使用 Release exe

1. 从 GitHub Releases 下载 `LenovoFanGuard.App.exe`（win-x64 自包含单文件）。
2. 右键「以管理员身份运行」。程序清单要求管理员权限（读取 CPU 温度需要
   LibreHardwareMonitor），每次启动会出现 UAC 确认。
3. 启动后驻留系统托盘：右键菜单可切换 Auto / ForceMax / Normal、开关后台挂机护航、
   打开纯黑护屏与仪表盘、设置强冷安全超时、注册/移除「开机静默自启（管理员）」。
4. 退出请在托盘菜单选择「退出」，程序会把风扇强制回落 `NORMAL(0)`。

### 从源码构建与验证

```bash
dotnet build LenovoFanGuard.sln -c Release
dotnet test LenovoFanGuard.sln -c Release --no-build
```

测试工程目前只有 `tests/LenovoFanGuard.Core.Tests`（111 个用例），App/CLI 还没有测试项目，
因此 `dotnet test LenovoFanGuard.sln` 的实际覆盖是 Core 层；这与 CI 的 Test 步骤口径一致。

本地发布 win-x64 单文件（产物在 `publish/win-x64`，该目录已在 `.gitignore` 中忽略）：

```bash
dotnet publish src/LenovoFanGuard.App/LenovoFanGuard.App.csproj \
  -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:PublishTrimmed=false \
  -p:DebugType=None -p:DebugSymbols=false \
  -o publish/win-x64
```

运行时要求：.NET 10 SDK（开发）/ .NET 10 Windows Desktop Runtime（运行源码构建版）。
`LibreHardwareMonitorLib` 读取真实 CPU 温度/功耗需要管理员权限；普通权限下自动降级为
`GetSystemTimes` CPU 占用率兜底触发。

## 支持机型

| 机型 | CPU / 系统 | 状态 | 备注 |
|---|---|---|---|
| Lenovo V15 G4 IRH (83FU) | i5-13420H / Windows 11 | 实测机型 | EnergyDrv IOCTL、DYTC GET/SET、强冷 8.95s 与 DYTC 30s 保活已实测；S0 Event 506 5+ 分钟长时验证待补 |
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
- [硬件协议](docs/HARDWARE-PROTOCOL.md)
- [发布验证记录（t9）](docs/t9-发布验证记录.md)
- [ADR 001：EnergyDrv 而非直写 EC](docs/ADR/001-energy-drv-over-ec.md)
- [ADR 002：.NET WinForms + LibreHardwareMonitorLib](docs/ADR/002-dotnet-winforms.md)

## License

MIT，见 [LICENSE](LICENSE)。

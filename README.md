# LenovoFanGuard

轻量、可测试、可长期演进的 Windows 硬件温控与风扇守护工具。首测机型
**Lenovo V15 G4 IRH (83FU) / i5-13420H**，目标场景是 S0 Modern Standby 下
息屏跑后台任务导致风扇停转与过热降频。

## English (short)

A lightweight Windows tray utility that keeps Lenovo laptop fans under control during
S0 modern standby and long background workloads. Built on .NET 10 + WinForms with a
fully testable Core layer.

## 当前状态

Phase 0（仓库骨架与契约）已落地：Solution、Core/App/Tests 三个项目、六个契约
类型、CI 骨架、硬件协议文档与 ADR 均就位。温控状态机、硬件 IOCTL、托盘 UI、
传感器接入按 `docs/任务蓝图-implementation_plan.md` 的分阶段路线推进。

## 快速上手

```bash
dotnet build LenovoFanGuard.sln
dotnet test LenovoFanGuard.sln
```

运行时要求：.NET 10 SDK（开发）/ .NET 10 Windows Desktop Runtime（运行）。
`LibreHardwareMonitorLib` 读取真实 CPU 温度/功耗需要管理员权限；普通权限下
自动降级为 `GetSystemTimes` CPU 占用率兜底触发。

## 支持机型

| 机型 | 状态 | 备注 |
|---|---|---|
| Lenovo V15 G4 IRH (83FU) | 实测机型 | EnergyDrv IOCTL / DYTC 协议已实测 |
| 其他联想机型 | 社区反馈 | 适配矩阵随 `docs/HARDWARE-PROTOCOL.md` 补充 |

## 安全说明

- **三级分级策略**：常驻 DYTC 性能档（SET `0x0012B001`，约 70%–85% 安全开度），高温才切
  强冷兜底，手动锁死强冷带安全超时（默认 3 小时）；禁止 24×7 死锁 100%。
- **退出兜底**：正常退出、关机/注销、未捕获异常均强制回落 `NORMAL(0)`；启动时读到的
  DYTC 初始档写回，读不到则只停续保、不写任何 DYTC 值。
- **S0 坑**：挂机护航必须带 `ES_DISPLAY_REQUIRED` 阻断 Event 506；纯黑护屏只是
  视觉黑屏，不触发系统息屏降速。

## 文档

- [任务蓝图](docs/任务蓝图-implementation_plan.md)
- [实机实测补充约束（优先）](docs/实机实测补充约束-2026-12-06.md)
- [硬件协议](docs/HARDWARE-PROTOCOL.md)
- [ADR 001：EnergyDrv 而非直写 EC](docs/ADR/001-energy-drv-over-ec.md)
- [ADR 002：.NET WinForms + LibreHardwareMonitorLib](docs/ADR/002-dotnet-winforms.md)

## License

MIT，见 [LICENSE](LICENSE)。

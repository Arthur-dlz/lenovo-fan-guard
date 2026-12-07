# HARDWARE-PROTOCOL — EnergyDrv / DYTC 实测协议

> 本文件记录 `Lenovo V15 G4 IRH (83FU) / i5-13420H` 在 Windows 11 S0 新型待机下的
> 实测协议。与《实施蓝图》冲突处以 `docs/实机实测补充约束-2026-12-06.md` 为准。

## 1. 设备与打开方式

- 设备名：`\\.\EnergyDrv`
- 普通权限即可打开与调用，无需管理员；实测零卡死。
- 写入后 EC 状态翻转有 **约 100–200ms** 延迟，读取状态需容忍该延迟。

## 2. 除尘强冷（100% 满转）双 IOCTL

| 方向 | IOCTL | 输入/输出 | 实测语义 |
|---|---|---|---|
| 写 | `0x831020C0` | `uint32[3]{6, 1, enabled}` | `enabled=1` → FAST（强冷），`enabled=0` → NORMAL |
| 读 | `0x831020C4` | 读 `uint32(14)` | 返回 `133` = NORMAL，`3` = FAST（全速） |

- 固件约 **9 秒**自动回落，因此需要每 **8.95s** 做一次 `NORMAL → FAST` 刷新维持满转。
- 禁止 24×7 死锁 100% 强冷；手动锁死必须带安全超时（默认 3h，2–4h 可配）。

## 3. DYTC 性能档（0x8310213C）

| 操作 | 参数 | 实测返回值 |
|---|---|---|
| Query | `0x00000000` | `0x50000101`（能力/状态有效） |
| GET 性能档 | `0x00000002` | 当前档位 |
| SET 性能档 | `0x0012B001` | 返回 `0x8012b01` |

- **待验证**：GET `0x00000002` 的返回值格式、以及该返回值能否直接作为 SET 参数回写，
  均未实测（已实测的只有 SET `0x0012B001` 返回 `0x8012b01`）；Phase 2 实机验证后
  回填本文件。

- DYTC 官方性能档是自动模式的**常驻底档**（官方安全开度约 70%–85%），约每 **30s**
  周期性续保性能档。
- 高温/高负载兜底才切 `0x831020C0` 强冷（100%）；低温回落**回落 DYTC 档**，不是 NORMAL。
- `0x0012B001` 只是 SET 请求值（实测返回 `0x8012b01`）；本工具没有实测到出厂既有
  档位，不得赋予「默认」语义。
- 启动时用 GET `0x00000002` 成功读到当前档位则记为 initialDytcMode；读取失败
  （`TryGetDytcPerformance` 返回 false）则视为没有初始档。
- 退出/异常/传感器连续失败兜底：强冷回落 `NORMAL(0)`；有初始档则写回，没有则只停
  续保、不写任何 DYTC 值。

## 4. S0 新型待机与 Event 506/507

- 仅 `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)` **无法阻止**
  `VIDEOIDLE`（5 分钟息屏）触发 **Event 506**（系统正在进入新型待机）。
- 一旦进入 Event 506，DAM 冻结后台温控进程、EC 停转风扇，直到输入触发 **Event 507**。
- 挂机护航必须使用 `ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED`
  （或等效 `PowerCreateRequest(PowerRequestDisplayRequired)`）；纯黑护屏只做视觉黑屏。
- 实机验证（**待执行，尚未验证**）：护航开启后息屏 5+ 分钟，`Microsoft-Windows-Kernel-Power`
  日志应零 Event 506；该验证需在 SleepGuard 实现（蓝图 Phase 1）与实机集成（Phase 2）
  完成后执行，实机结果回填本文件。

## 5. 温度读取边界

| 权限/来源 | 能力 | 用途 |
|---|---|---|
| 普通权限 ACPI 热区 `\_tz.tz00` | 仅主板环境温度（实测 ≈27.9°C） | **不能**作为 CPU 触发依据 |
| 管理员 + LibreHardwareMonitorLib | CPU Package/Core 温度、功耗、频率、降频标志 | 自动温控主依据 |
| 无管理员降级 | `GetSystemTimes` CPU 占用率 | 占用率阈值兜底触发（可配） |

传感器连续读取失败时必须自动回落安全策略并在托盘提示，不阻塞 UI 线程。

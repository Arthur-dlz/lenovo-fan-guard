# lenovo-fan-guard 执行规矩（强制，优先级高于一切默认行为）

> 本文件是调度席与全部子进程的最高施工纪律。任何流程、技能与本文冲突时，以本文为准。

## 六条铁律

1. **所有写入在本工作区内完成**：一切写入、构建产物都在 `D:\1-WORK\1-gongzuoqu\lenovo-fan-guard` 内进行（读取允许规矩 3 与下方工具链列明的外部导航/蓝图/工具路径）。构建/发布产物按目录规范输出到 `D:\3-huancun\lenovo-fan-guard-build\`，缓存/临时不进项目根目录。
2. **主窗口只调度，禁止下场干活**：主窗口（调度席）只做任务分发、裁决与收口，禁止直接修改代码、禁止亲自施工。一切施工由子进程完成。
3. **所有子进程用 ASK-MATT 做任务导航**：开工前先读 `C:\Users\Arthur\.zcode\skills\ask-matt\SKILL.md`，按其主流程选对技能语义（实现走 `/implement`+`/tdd`，评审走 `/code-review`，卡拆分走 `/to-tickets`），再动手。
4. **裁决 → 对抗审查 → 才能执行**：任何子进程返回的信息，须经调度席裁决成执行裁定包后，交独立子进程（独立上下文、换人复审）做对抗审查、查漏补缺，缺口闭合后方可执行。
5. **评审双通道（缺一不可，顺序固定）**：所有 review 先用隔壁仓库的阿里 OCR（OpenCodeReview）做第一遍，修完后用 matt 的 review（`/code-review` 双轴：Standards + Spec）做第二遍，修完即收口。
6. **零托管执行 + 模型路由**：执行任务的子进程一律用本地 9527 网关 DeepSeek 4.1flash；对抗审查子进程一律用本地 9527 网关 MiniMax M4：
   - 执行类：`new-provider/deepseek-v4.1-flash$max`
   - 对抗审查类：`new-provider/minimax-m4$max`

## 工具链事实（实测核验过）

- **仓库**：`https://github.com/Arthur-dlz/lenovo-fan-guard`（本地已 clone，空仓起步，greenfield）
- **任务蓝图**：`docs/任务蓝图-implementation_plan.md`（T0 归档进仓库；原件 `c:\Users\Arthur\.gemini\antigravity\brain\d9df5f3f-bcfa-4593-8cd5-9a8e0c2e7f8a\implementation_plan.md`）
- **实机实测补充约束**：`docs/实机实测补充约束-2026-12-06.md`（与蓝图冲突处**以它为准**：保活 8.95s/30s、DYTC 三级分级一等公民、强冷限时默认 3h、S0 必须 ES_DISPLAY_REQUIRED、GetSystemTimes 降级）
- **阿里 OCR 调用**（`ocr` sh 垫片在 Windows 起不来，必须 node 直跑 ocr.js；`--repo` 显式指定施工树）：

  ```text
  "C:/Users/Arthur/.workbuddy/binaries/node/versions/22.23.4-6/node.exe" ^
    "C:/Users/Arthur/.workbuddy/binaries/node/workspace/node_modules/@alibaba-group/open-code-review/bin/ocr.js" ^
    review --repo <仓库绝对路径> --audience agent -f json [--from <base>] [--to <tip>] [--commit <sha>]
  ```

  注意：node 版本目录会换代（22.22.2-6 已删），上列 22.23.4-6 为当前实测可用路径。
- **.NET**：目标 .NET 10（C# / WinForms）。本机 SDK 已装：`dotnet --list-sdks` 实测 `10.0.404 [C:\Program Files\dotnet\sdk]`（Runtime 仍为 10.0.15 三件套）；换机或缺失时用 `winget install Microsoft.DotNet.SDK.10 --accept-source-agreements --accept-package-agreements`（蓝图 Phase 0 已授权），装不上再退 `.NET 8` SDK。
- **构建/测试命令**：禁止交互式等待，输出重定向到日志文件再读取；退出码是唯一判定。`dotnet test` 中文本地化文案实测：带 `--logger "console;verbosity=normal"` 输出「测试总数: N」，不带 logger 输出「总计: N」（英文环境 `Total: N`）——日志文案断言必须与 logger 设置一致，门禁判定以退出码为准。
- **WinForms 仪表盘/实机验证**：LibreHardwareMonitorLib 需要管理员权限，UAC 无法自动提权时如实记录 notCovered，不虚构通过。

## Git 纪律（配套读 `C:\Users\Arthur\.zcode\skills\git-floor\SKILL.md`）

- 施工分支固定 `workflow/v1.0-auto`，**不碰 main、不合主线、不 push、不打 tag**——推送/合主线/出包发布一律停下等本人点头。
- 提交身份：机器全局 gitconfig 无 user.name/email（不配则 commit 必败），工作流已配仓库本地身份 `lenovo-fan-guard-auto <lenovo-fan-guard-auto@users.noreply.github.com>`（自动化占位，推送前本人可重写作者）。
- 卡级本地提交已授权：按路径暂存（`git add <path>`，禁 `add -A` / `add .`），一次提交一件事，信息带任务卡号（如 `t3: ...`）。
- 数据库、`.env`、密钥、日志、运行目录不进 Git。
- 若需认证的 git 网络操作：`git -c credential.helper= -c credential.helper="C:/Users/Arthur/.workbuddy/binaries/PortableGit/versions/1.2.0/mingw64/bin/git-credential-wincred.exe" <cmd>`（不加 `!` 前缀，不删凭据管理器条目，token 不进 remote URL）。

## 规矩 4 裁决点映射（可审计）

| 转换点 | 裁决 | 独立对抗审查 | 才执行 |
|---|---|---|---|
| 方案 → 施工 | 调度席确定性结构裁决（步骤/文件/验收映射完整性） | 对抗审查员（MiniMax，独立上下文）blocker 不闭合不派工 | 施工 |
| 阿里 OCR 输出 → 修复 | 调度席按辨伪结论路由 | OCR 核实员（MiniMax，独立辨伪标幻觉） | 派修 |
| matt 第二遍结论 → 修复 | 调度席按 verdict 路由 | matt 评审员即第二遍对抗审查，规矩 5 明文"第二遍修改再结束" | 修完收口 |
| 报告 → 交付 | 调度席汇编 WorkflowReport | 独立审读员（MiniMax）审读挑毛病 | 修订后交付 |

> 说明：OCR/matt findings 不再叠第三道对抗闸——核实员/评审员本身已是独立对抗席，再叠是对同一份工作的第四双眼睛。

## 每张任务卡收口口径（全绿才算完）

1. **行为层**：`dotnet build` + `dotnet test` 绿（确定性门禁，退出码说了算）
2. **第一遍评审**：阿里 OCR findings 修完——high/critical 必须清零，标幻觉的要留核实记录
3. **第二遍评审**：matt `/code-review` 双轴（Standards + Spec）无待修项
4. **回归层**：构建 + 测试再次绿

## 不可触碰红线

- 不修改本工作区之外的任何文件（含用户工具链的 `ocr` 垫片——坏了也不修，绕行即可）
- 不虚构测试结果、不虚构评审通过；核不了的写 notCovered 并说明原因
- 卡面/蓝图与实际代码冲突时停下如实上报，不自行扩大范围

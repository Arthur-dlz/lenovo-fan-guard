// lenovo-fan-guard 零托管施工工作流（v2：对抗审查后热修）
// 调度席裁决 → 独立对抗审查 → 执行；评审双通道：阿里 OCR 第一遍 + matt review 第二遍。
// 全程在工作区内、走 workflow/v1.0-auto 分支；不 push、不打 tag、不碰 main。
// 施工序列刻意串行：所有卡共享同一 git 工作树与 obj/bin，无法安全并发写。

interface Ticket {
  /** 任务卡号，如 t0。 */
  id: string;
  /** 这张卡要达成什么，一句话。 */
  goal: string;
  /** 改动面（工作区相对路径）。 */
  scope: string[];
  /** 验收标准，逐条来自蓝图。 */
  acceptance: string[];
  /** 建议的定向测试命令/过滤器。 */
  testHint: string;
}

interface Plan {
  /** 方案摘要，一两句话。 */
  summary: string;
  /** 施工步骤清单，每步一句话，按序执行。 */
  steps: string[];
  /** 预计改动的文件（工作区相对路径）。 */
  files: string[];
  /** 测试方案：测什么、怎么测。 */
  testPlan: string;
  /** 验收标准逐条 → 如何落实。 */
  acceptanceMap: string[];
  /** 已识别风险与未决点；没有就写 ["无"]。 */
  risks: string[];
}

interface Gap {
  /** blocker=不闭合不能开工；minor=可带病施工的小瑕疵。 */
  severity: "blocker" | "minor";
  /** 缺口是什么，一句话。 */
  problem: string;
  /** 证据：真实 file:line 原文或命令输出片段。 */
  evidence: string;
  /** 一句话最小改法。 */
  suggestion: string;
}

interface AdversarialVerdict {
  /** 缺口闭合、方案可执行时为 true。 */
  approved: boolean;
  /** 逐条缺口。 */
  gaps: Gap[];
  /** 用自己的话复述方案要点（证明真读了），≤5 行。 */
  restated: string;
}

interface ImplReport {
  /** 实际改动文件（工作区相对路径）。 */
  changedFiles: string[];
  /** 施工摘要，≤10 行。 */
  summary: string;
  /** 自己跑过的过滤测试命令与结果；没跑写原因。 */
  selfTest: string;
  /** 提交信息（自用 + 脚本兜底补交用，带卡号，如 "t3: ..."）。 */
  commitMessage: string;
}

interface GateOutcome {
  passed: boolean;
  /** 失败发生在 build/test/error；通过时为 "ok"。 */
  stage: string;
  /** 失败输出尾部；通过时为空。 */
  tail: string;
}

interface OcrVerdict {
  /** OCR 报告的 findings 总数。 */
  total: number;
  /** 核实为真且必须修（high/critical）：file:line + 一句话。 */
  mustFix: string[];
  /** 核实为真但可延后（low/medium）：file:line + 一句话。 */
  minor: string[];
  /** 核不实、判为幻觉的：OCR 原文 + 为什么不可信。 */
  hallucinated: string[];
  /** 补充说明（盲区、工具失败、疑覆盖不全等）；没有写 "无"。 */
  note: string;
}

interface MattFindings {
  /** pass=无待修项；revise=有必须修的。 */
  verdict: "pass" | "revise";
  /** 待修项：file:line + 一句话 + 轴归属（Standards/Spec）。 */
  findings: string[];
  /** 观察但不必修的；没有写 []。 */
  observations: string[];
}

interface TicketReport {
  id: string;
  /** done=四层收口全绿；blocked=有未闭合缺口；skipped=未派工。 */
  status: "done" | "blocked" | "skipped";
  /** 一句话收口说明。 */
  summary: string;
  /** 各门禁状态一句话。 */
  gates: string;
}

interface Finding {
  /** 位置：文件路径或任务卡号。 */
  where: string;
  /** 发现了什么，一句话。 */
  what: string;
  /** 证据：命令与输出，或 file:line。 */
  evidence: string;
  /** verified=有独立核实；unconfirmed=核实未通过或未核实。 */
  status: "verified" | "unconfirmed";
  /** low/medium/high。 */
  severity: "low" | "medium" | "high";
}

interface WorkflowReport {
  conclusion: string;
  findings: Finding[];
  verified: string[];
  notCovered: string[];
}

const REPO = "D:/1-WORK/1-gongzuoqu/lenovo-fan-guard";
// 所有 git/dotnet 调用都用绝对路径或 -C 锚定仓库，不依赖运行器 cwd（world.run 的 cwd 是工作区，脚本不自证）
const SLN = REPO + "/LenovoFanGuard.sln";
const APP_PROJ = REPO + "/src/LenovoFanGuard.App/LenovoFanGuard.App.csproj";
const OCRJS = "C:/Users/Arthur/.workbuddy/binaries/node/workspace/node_modules/@alibaba-group/open-code-review/bin/ocr.js";
const BLUEPRINT = "c:/Users/Arthur/.gemini/antigravity/brain/d9df5f3f-bcfa-4593-8cd5-9a8e0c2e7f8a/implementation_plan.md";
// 机器全局 gitconfig 无提交身份（git var GIT_AUTHOR_IDENT 实测 fatal），仓库本地配置自动化身份；
// 推送前本人可重写作者。隔壁仓库惯例：WXMP=Antigravity、TH9320=GitHub noreply 账号。
const GIT_NAME = "lenovo-fan-guard-auto";
const GIT_EMAIL = "lenovo-fan-guard-auto@users.noreply.github.com";

const TICKETS: Ticket[] = [
  {
    id: "t0",
    goal: "仓库骨架与契约：Solution/三个项目/.gitignore/LICENSE/README骨架/docs/ci.yml骨架，外加六个契约接口文件",
    scope: ["LenovoFanGuard.sln", "src/LenovoFanGuard.Core/", "src/LenovoFanGuard.App/", "tests/LenovoFanGuard.Core.Tests/", ".gitignore", "LICENSE", "README.md", "docs/", ".github/workflows/ci.yml"],
    acceptance: [
      "Solution 文件名固定 LenovoFanGuard.sln；项目目录与蓝图 §2 完全一致",
      "契约接口齐全且可编译：IFanController、IEnergyDrvTransport、ITelemetryProvider、TelemetrySnapshot、ISleepGuard、ThermalPolicyConfig",
      "dotnet build 与 dotnet test 绿灯",
      "docs/任务蓝图-implementation_plan.md 归档完成；docs/实机实测补充约束-2026-12-06.md（已预先放入 docs/）随骨架一并入库；docs/HARDWARE-PROTOCOL.md 含实测记录（EnergyDrv 强冷双 IOCTL、DYTC 0x8310213C 全参数、8.95s/30s 保活节奏、100–200ms 翻转、Event 506/507 S0 证据链、温度读取边界）；docs/ADR/001、002 骨架就位（ADR 002 记录三级分级护轴承策略取舍）",
      ".gitignore 首行含 .zcode/（agent 工作目录不进库）",
    ],
    testHint: "dotnet test（全量）",
  },
  {
    id: "t1",
    goal: "ThermalPolicyConfig + ThermalPolicyEngine：三级分级（EC 自主/DYTC 性能档/强冷满转）状态机，迟滞防抖 + 强冷限时安全超时",
    scope: ["src/LenovoFanGuard.Core/Control/", "tests/LenovoFanGuard.Core.Tests/"],
    acceptance: [
      "自动模式常驻 DYTC 性能档底档：≥75°C（可配 75–80）持续 3 秒切强冷兜底，≤60°C（可配 60–65）持续 5 秒回落 DYTC 档（不是回落 NORMAL）",
      "手动锁死强冷带安全超时：默认 3 小时（2–4h 可配），超时自动回落自动温控",
      "临界温度反复穿越时风扇不抖动（迟滞验证）",
      "三级状态机纯逻辑、无 UI/硬件依赖，可脱硬件单测",
    ],
    testHint: "dotnet test --filter ThermalPolicyEngine",
  },
  {
    id: "t2",
    goal: "Hardware 层：EnergyDrv 强冷传输 + DYTC 性能档传输 + EnergyDrvFanController（Mock 传输层）",
    scope: ["src/LenovoFanGuard.Core/Hardware/", "tests/LenovoFanGuard.Core.Tests/"],
    acceptance: [
      "强冷切换 {6,1,1}/{6,1,0} 与状态读 133(NORMAL)/3(FAST) 语义封装正确（Mock 验证）；写后 EC 翻转 100–200ms 延迟容错",
      "强冷续保：每 8.95s 做 NORMAL→FAST 刷新维持满转（不是 8.98s）",
      "DYTC 传输层：Query 0x00000000→0x50000101、GET 0x00000002 / SET 0x0012B001 语义封装，每 30s 续保性能档",
      "退出/异常/传感器连续失败：强冷回落 NORMAL(0) 且 DYTC 回默认档，不死锁不阻塞；禁止 24×7 死锁 100%",
    ],
    testHint: "dotnet test --filter EnergyDrvFanController",
  },
  {
    id: "t3",
    goal: "Persistence/JsonConfigStore：%AppData%\\LenovoFanGuard\\config.json 读写",
    scope: ["src/LenovoFanGuard.Core/Persistence/", "tests/LenovoFanGuard.Core.Tests/"],
    acceptance: [
      "配置读写、缺省值、损坏文件容错均可单测",
      "阈值/模式/挂机护航配置项与 ThermalPolicyConfig 对齐",
    ],
    testHint: "dotnet test --filter JsonConfigStore",
  },
  {
    id: "t4",
    goal: "Telemetry 契约实现骨架 + Power/ExecutionStateSleepGuard 防息屏",
    scope: ["src/LenovoFanGuard.Core/Telemetry/", "src/LenovoFanGuard.Core/Power/", "tests/LenovoFanGuard.Core.Tests/"],
    acceptance: [
      "TelemetrySnapshot（温度/功耗/占用/降频）与 ITelemetryProvider 可 Mock 单测",
      "挂机护航必须 ES_CONTINUOUS|ES_SYSTEM_REQUIRED|ES_DISPLAY_REQUIRED（或等效 PowerCreateRequest(PowerRequestDisplayRequired)）阻断 Event 506：封装与释放路径可单测",
      "无管理员降级触发：GetSystemTimes CPU 占用率兜底（温度不可读时），可单测",
      "LibreHardwareTelemetryProvider 留真实现骨架（真硬件接入在 t5）",
    ],
    testHint: "dotnet test --filter SleepGuard|Telemetry",
  },
  {
    id: "t5",
    goal: "硬件与传感器实测集成：真 EnergyDrv IOCTL + LibreHardwareMonitor + CLI 实机验证工具",
    scope: ["src/LenovoFanGuard.Core/Hardware/", "src/LenovoFanGuard.Core/Telemetry/", "src/LenovoFanGuard.Cli/", "LenovoFanGuard.sln", "tests/LenovoFanGuard.Core.Tests/"],
    acceptance: [
      "真 IOCTL 落地（对照 docs/HARDWARE-PROTOCOL.md 与 docs/实机实测补充约束-2026-12-06.md）：EnergyDrv 强冷双 IOCTL + DYTC 0x8310213C 全套（Query/GET/SET）",
      "CLI 验证工具：读温度/功耗/占用、三级档位切换、强冷 8.95s 续保与自动回落、DYTC 30s 续保；LenovoFanGuard.Cli 是蓝图 §2 目录树之外的 Phase 2 补充项目，必须入 sln 受 build/test 门禁覆盖",
      "实机验证尽力而为（含 Event 506/507 阻断验证、8.95s/30s 节奏、100–200ms 翻转）：跑不了（UAC/非联想硬件）如实记录 notCovered，不虚构",
    ],
    testHint: "dotnet test --filter Hardware；再跑 CLI 实机验证",
  },
  {
    id: "t6",
    goal: "App 主体：Program.cs（单实例互斥+UAC清单+异常退出回落）+ TrayApplicationContext（动态温度图标+一键菜单）",
    scope: ["src/LenovoFanGuard.App/Program.cs", "src/LenovoFanGuard.App/TrayApplicationContext.cs", "src/LenovoFanGuard.App/app.manifest"],
    acceptance: [
      "托盘图标颜色随温度渐变（绿<65/黄65-79/红≥80）",
      "右键一键菜单含：Auto/ForceMax/Normal 三模式切换（持久化）、后台挂机护航开关、纯黑护屏入口、仪表盘入口、退出；锁死强冷带安全超时（默认 3h，2–4h 可配）与超时托盘提示，托盘/菜单显示当前档位（EC 自主/DYTC 性能档/强冷满转）",
      "正常退出、关机注销、未捕获异常均强制发 NORMAL(0)",
      "单实例互斥锁 + UAC 清单（app.manifest）落地（蓝图 §2 Program.cs）",
      "传感器读取连续失败时自动回落安全策略并在托盘提示（蓝图 §3.4）",
    ],
    testHint: "dotnet build（UI 层以构建+评审收口，逻辑尽量下沉 Core）",
  },
  {
    id: "t7",
    goal: "DashboardForm：实时数据面板（封装温度/最高核心/功耗/占用/风扇档位/降频标志）+ 阈值设置",
    scope: ["src/LenovoFanGuard.App/DashboardForm.cs"],
    acceptance: [
      "面板展示蓝图 §3.1 全部数据项 + 当前档位与强冷剩余限时",
      "阈值修改即时生效并持久化",
      "UI 线程不被硬件读取阻塞",
    ],
    testHint: "dotnet build（UI 层以构建+评审收口）",
  },
  {
    id: "t8",
    goal: "BlackoutScreenForm 纯黑护屏 + StartupTaskHelper 开机静默自启",
    scope: ["src/LenovoFanGuard.App/BlackoutScreenForm.cs", "src/LenovoFanGuard.App/StartupTaskHelper.cs"],
    acceptance: [
      "纯黑无边框顶层窗体，按任意键/移动鼠标退出",
      "一键注册/移除计划任务（开机管理员静默自启）",
      "护屏期间阻断 Event 506、不触发 S0 降速（与 SleepGuard 的 ES_DISPLAY_REQUIRED 联动）",
      "纯黑护屏与挂机护航可从托盘一键开（与 t6 菜单联动）",
    ],
    testHint: "dotnet build（UI 层以构建+评审收口）",
  },
  {
    id: "t9",
    goal: "CI 与发布收口：ci.yml 完整（build+test+tag 发布）、README 完整（中英文/机型矩阵/安全说明）、publish 单文件验证",
    scope: [".github/workflows/ci.yml", "README.md", "docs/"],
    acceptance: [
      "ci.yml：push/PR 跑 build+test，打 tag 自动生成 win-x64 单文件 exe",
      "README 含中英文简介、支持机型矩阵（含 V15 G4 IRH 83FU 实测行）、快速上手、安全说明（三级护轴承策略、强冷限时、S0 坑）",
      "dotnet publish 单文件命令本地验证通过（集成阶段执行并回写 t9 状态；产物输出到 D:/3-huancun/lenovo-fan-guard-build）",
    ],
    testHint: "dotnet build + dotnet test + dotnet publish（本地验证，不推送）",
  },
];

artifact.board("tickets", {
  title: "任务卡施工进度",
  description: "每张卡的实时状态：派工中 / 收口 / 拦截 / 跳过。",
  key: "id",
  status: "status",
  columns: ["running", "done", "blocked", "skipped"],
  cardTitle: "id",
  detail: [{ field: "goal" }],
});

// —— 角色班底：执行类一律 DeepSeek 4.1flash，对抗审查类一律 MiniMax M4（9527 网关）——

const planner = agent("蓝图规划员", {
  model: model("new-provider/deepseek-v4.1-flash$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md（最高施工纪律）与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md（任务导航），再动手。" +
    `你是本项目蓝图规划员。只读：可读文件、跑只读命令，禁止修改任何文件、禁止 git 写。任务蓝图原件在 ${BLUEPRINT}，仓库归档后以 docs/任务蓝图-implementation_plan.md 为准；docs/实机实测补充约束-2026-12-06.md 是实机实测结论，与蓝图冲突处以补充约束为准。` +
    "把任务卡拆成可施工方案：步骤落到具体文件，测试方案给出过滤命令，验收逐条映射到做法。与蓝图冲突的取舍写进 risks。用中文。",
});

const adversary = agent("对抗审查员", {
  model: model("new-provider/minimax-m4$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md 与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md，再动手。" +
    "你是独立对抗审查员（独立上下文，没看过任何施工过程）。对『执行裁定包』（任务卡 + 施工方案 + 调度席裁决记录）查漏补缺。核对依据：docs/任务蓝图-implementation_plan.md 与 docs/实机实测补充约束-2026-12-06.md（后者优先）。" +
    "只读：可读文件、跑只读命令，禁止修改任何文件。立场默认怀疑：漏掉的验收、与蓝图冲突的取舍、接口/并发/异常路径风险、测试盲区，逐条找证据（真实 file:line 或命令输出片段）。" +
    "先用自己的话复述方案要点证明真读了，再列缺口，按 blocker/minor 分级；blocker=不闭合不能开工。方案没问题就 approved=true、gaps=[]。用中文。",
});

const implementer = agent("施工实现者", {
  model: model("new-provider/deepseek-v4.1-flash$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md 与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md（施工语义走 /implement + /tdd），动 git 前再读 C:/Users/Arthur/.zcode/skills/git-floor/SKILL.md。" +
    "你是施工实现者，按裁定包 TDD 施工：先红后绿，一个切片一个切片来。要求：" +
    "1) 只改任务卡范围内的文件，改完 git status 自核清单；" +
    "2) 构建/测试输出重定向到日志文件再读，禁止交互式等待；完整测试套件由脚本门禁统一跑，你只跑过滤测试；" +
    "3) 本地提交是你的责任：施工结束前必须自己完成卡级本地提交（按路径暂存，禁 add -A/.；一次提交一件事；信息带卡号如 t1: ...）。提交身份已配在仓库本地配置，直接 git commit 即可。脚本只在你漏交时兜底补交。不 push、不碰 main、不 reset/clean、不删任何数据/日志/密钥；" +
    "4) 禁止虚构测试结果；跑不了的如实写原因；5) 卡面与实际代码冲突时停下如实上报，不自行扩大范围。用中文。",
});

const ocrVerifier = agent("OCR 核实员", {
  model: model("new-provider/minimax-m4$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md 与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md，再动手。" +
    "你是阿里 OCR 输出的辨伪核实员（对抗立场）。只读：可读源码、跑只读命令，禁止修改任何文件。" +
    "对 OCR 输出逐条辨伪：high/critical 必须回读源码核实，核不实判幻觉并写明理由；核实为真的分 mustFix（必须修）/minor（可延后）。" +
    "证据只认真实 file:line，不接受 OCR 文本自证。OCR 是机器评审，认识它的系统性误报（小号灰字丢失、0./8. 混淆、中文部首抖动）。" +
    "输出被截断时用 `ocr session` 子命令（node 直跑 ocr.js，见 AGENTS.md 调用式）查看完整会话；findings 数与 diff 规模明显不匹配时在 note 标注'疑覆盖不全'。用中文。",
});

const mattReviewer = agent("matt 评审员", {
  model: model("new-provider/minimax-m4$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md 与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md，评审严格走其 /code-review 双轴（Standards 规范轴 + Spec 需求轴）。" +
    "你是 matt 评审员（独立上下文，没看过施工过程）：对本卡改动做第二遍评审。只读：可读文件、跑只读命令，禁止修改任何文件。" +
    "逐文件过双轴：问题带 file:line 与轴归属；需求轴对着任务卡验收与蓝图逐条核，验收没落实的就是 finding。用中文。",
});

const integrationReviewer = agent("集成 matt 评审员", {
  model: model("new-provider/minimax-m4$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md 与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md，评审走 /code-review 双轴。" +
    "你是集成评审员（全新独立上下文）：只看跨卡缝——架构一致性、接口缝、配置一致性、README/文档与实现相符度。逐卡评审已做过，不要重复逐文件扫。只读，禁止修改任何文件。用中文。",
});

const reportWriter = agent("报告撰写员", {
  model: model("new-provider/deepseek-v4.1-flash$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md 与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md，再动手。" +
    "你是交付报告撰写员。只读：禁止修改任何文件（除非被明确要求把报告落盘成文件）。把施工流水账写成给本人看的交付报告：结论先行、按卡列收口、写清验证了什么、没覆盖什么、放行命令。用中文大白话。",
});

const reportReader = agent("独立审读员", {
  model: model("new-provider/minimax-m4$max"),
  system:
    "先读 D:/1-WORK/1-gongzuoqu/lenovo-fan-guard/AGENTS.md 与 C:/Users/Arthur/.zcode/skills/ask-matt/SKILL.md，再动手。" +
    "你是独立审读员（没看过施工过程）。只读：禁止修改任何文件。只凭报告文本挑毛病：哪里没说清、哪里主张没证据、本人接下来会问什么。不替撰写员写报告，只列问题。用中文。",
});

// —— 确定性门禁与工具函数（world.run 命令名均为调用点字面量）——

// —— 模型返回值运行时归一化：ask<T> 的 schema 校验之外再兜一层，字段畸形时不至于让 .length/.filter 打死整跑 ——
function asRecord(v: unknown): Record<string, unknown> {
  return v !== null && typeof v === "object" && !Array.isArray(v) ? (v as Record<string, unknown>) : {};
}

function asString(v: unknown): string {
  if (typeof v === "string") return v;
  if (v === null || v === undefined) return "";
  try {
    const s = JSON.stringify(v);
    return s === undefined ? String(v) : s;
  } catch {
    return String(v);
  }
}

function asStringArray(v: unknown): string[] {
  if (!Array.isArray(v)) return [];
  return v.map((x) => (typeof x === "string" ? x : asString(x))).filter((s) => s.length > 0);
}

function normalizePlan(raw: unknown): Plan {
  const o = asRecord(raw);
  return {
    summary: asString(o.summary),
    steps: asStringArray(o.steps),
    files: asStringArray(o.files),
    testPlan: asString(o.testPlan),
    acceptanceMap: asStringArray(o.acceptanceMap),
    risks: asStringArray(o.risks),
  };
}

function normalizeAdversarial(raw: unknown): AdversarialVerdict {
  const o = asRecord(raw);
  const gaps = Array.isArray(o.gaps) ? o.gaps : [];
  return {
    approved: o.approved === true,
    gaps: gaps.map((g) => {
      const go = asRecord(g);
      return {
        // 缺失/未知 severity 按 blocker 处理（fail-closed），不让畸形缺口混过审查
        severity: go.severity === "minor" ? "minor" : "blocker",
        problem: asString(go.problem),
        evidence: asString(go.evidence),
        suggestion: asString(go.suggestion),
      };
    }),
    restated: asString(o.restated),
  };
}

function normalizeImpl(raw: unknown): ImplReport {
  const o = asRecord(raw);
  return {
    changedFiles: asStringArray(o.changedFiles),
    summary: asString(o.summary),
    selfTest: asString(o.selfTest),
    commitMessage: asString(o.commitMessage) || "auto commit",
  };
}

function normalizeOcrVerdict(raw: unknown): OcrVerdict {
  const o = asRecord(raw);
  return {
    total: typeof o.total === "number" && Number.isFinite(o.total) ? o.total : -1,
    mustFix: asStringArray(o.mustFix),
    minor: asStringArray(o.minor),
    hallucinated: asStringArray(o.hallucinated),
    note: asString(o.note),
  };
}

function normalizeMattFindings(raw: unknown): MattFindings {
  const o = asRecord(raw);
  return {
    // 缺失/未知 verdict 按 revise 处理（fail-closed）
    verdict: asString(o.verdict).toLowerCase() === "pass" ? "pass" : "revise",
    findings: asStringArray(o.findings),
    observations: asStringArray(o.observations),
  };
}

/** 卡范围判定：目录项以 "/" 结尾按前缀匹配；"." 代表整个仓库；其余按文件精确匹配（防 sln.bak 之类误吞）。 */
function isInScope(file: string, scope: string[]): boolean {
  const f = file.replace(/\\/g, "/").replace(/^\.\//, "");
  return scope.some((raw) => {
    const s = raw.replace(/\\/g, "/");
    if (s === "." || s === "./") return true;
    if (s.endsWith("/")) return f === s.slice(0, -1) || f.startsWith(s);
    return f === s;
  });
}

/** OCR 核实员的 note 是否等于“没有补充”：容忍空串与常见“无”式说法，但不吞掉“无法…”这类真备注。 */
function isNoNote(note: string): boolean {
  const s = note.trim();
  return s === "" || /^(无|无补充|无备注|暂无|none|n\/a)[。.]?$/i.test(s);
}

async function runBuildTest(): Promise<GateOutcome> {
  try {
    const b = await world.run("dotnet", ["build", SLN, "-v", "q"], { timeoutMs: 600000, output: { tail: 16384 } });
    if (b.exitCode !== 0) {
      return { passed: false, stage: "build", tail: (b.stderr + "\n" + b.stdout).slice(-2400) };
    }
    const t = await world.run("dotnet", ["test", SLN, "--no-build", "-v", "q"], { timeoutMs: 600000, output: { tail: 16384 } });
    if (t.exitCode !== 0) {
      return { passed: false, stage: "test", tail: (t.stderr + "\n" + t.stdout).slice(-2400) };
    }
    return { passed: true, stage: "ok", tail: "" };
  } catch (e) {
    return { passed: false, stage: "error", tail: "门禁命令异常（超时/拉起失败）：" + String(e) };
  }
}

async function revParseHead(): Promise<string> {
  const r = await world.run("git", ["-C", REPO, "rev-parse", "HEAD"], { output: { tail: 256 } });
  return r.exitCode === 0 ? r.stdout.trim() : "";
}

/** ocr 调用（node 直跑 ocr.js）；显式取尾部输出并兜底字符串，超时/拉起失败降级为 exitCode=-1，不打死整跑。 */
async function safeRunOcr(ocrArgs: string[], timeoutMs: number): Promise<{ exitCode: number; stdout: string; stderr: string }> {
  try {
    const r = await world.run("C:/Users/Arthur/.workbuddy/binaries/node/versions/22.23.4-6/node.exe", ocrArgs, { timeoutMs, output: { tail: 262144 } });
    return {
      exitCode: typeof r.exitCode === "number" ? r.exitCode : -1,
      stdout: typeof r.stdout === "string" ? r.stdout : "",
      stderr: typeof r.stderr === "string" ? r.stderr : "",
    };
  } catch (e) {
    return { exitCode: -1, stdout: "", stderr: "world.run 异常（超时/拉起失败）：" + String(e) };
  }
}

/** 兜底卡级提交：git status 自核 → 只收卡范围内的路径 → 路径限定提交（不把 index 里越界暂存一起带走）。返回提交后的 HEAD。 */
async function ensureCommitted(files: string[], scope: string[], message: string): Promise<string> {
  const st = await world.run("git", ["-C", REPO, "status", "--short"], { output: { tail: 4096 } });
  log(`提交前自检 git status：${st.stdout.trim().slice(0, 300)}`);
  const scoped = files.filter((f) => isInScope(f, scope));
  const dropped = files.filter((f) => !isInScope(f, scope));
  if (dropped.length > 0) log(`以下路径超出卡范围，未代为暂存（实现者自查）：${JSON.stringify(dropped)}`);
  if (scoped.length > 0) {
    const pending = await world.run("git", ["-C", REPO, "status", "--porcelain", "--", ...scoped], { output: { tail: 4096 } });
    if (pending.exitCode !== 0) {
      log(`卡范围状态检查失败（exit ${pending.exitCode}），跳过兜底提交：${(pending.stderr + pending.stdout).slice(-600)}`);
      return await revParseHead();
    }
    if (pending.stdout.trim() === "") {
      log("卡范围内无未提交改动（实现者已自行提交），跳过兜底提交");
    } else {
      const add = await world.run("git", ["-C", REPO, "add", "--", ...scoped], { output: { tail: 1024 } });
      if (add.exitCode !== 0) {
        log(`git add 失败（exit ${add.exitCode}）：${(add.stderr + add.stdout).slice(-600)}`);
      } else {
        // 路径限定提交：index 里可能残留实现者越界暂存，裸 commit 会一并带走
        const commit = await world.run("git", ["-C", REPO, "commit", "-m", message, "--", ...scoped], { output: { tail: 2048 } });
        if (commit.exitCode !== 0) log(`git commit 失败（exit ${commit.exitCode}）：${(commit.stderr + commit.stdout).slice(-1200)}`);
      }
    }
  }
  return await revParseHead();
}

function ocrReviewArgs(base: string, tip: string): string[] {
  return [OCRJS, "review", "--repo", REPO, "--audience", "agent", "-f", "json", "--from", base, "--to", tip];
}

// ═══ 阶段一：构建环境与工作分支 ═══

phase("准备构建环境与工作分支");
const sdkCheck = await world.run("dotnet", ["--list-sdks"], { output: { tail: 4096 } });
let sdkReady = sdkCheck.stdout.indexOf("10.") >= 0 || sdkCheck.stdout.indexOf("8.") >= 0;
if (!sdkReady) {
  log("未检测到 .NET SDK，按蓝图 Phase 0 安装 Microsoft.DotNet.SDK.10");
  try {
    const w = await world.run("winget", ["install", "Microsoft.DotNet.SDK.10", "--accept-source-agreements", "--accept-package-agreements", "--silent"], { timeoutMs: 1800000, output: { tail: 8192 } });
    if (w.exitCode !== 0) {
      log(`SDK.10 安装失败（exit ${w.exitCode}），退而装 .NET 8 SDK`);
      await world.run("winget", ["install", "Microsoft.DotNet.SDK.8", "--accept-source-agreements", "--accept-package-agreements", "--silent"], { timeoutMs: 1800000, output: { tail: 8192 } });
    }
  } catch (e) {
    log("winget 安装异常：" + String(e));
  }
  const recheck = await world.run("dotnet", ["--list-sdks"], { output: { tail: 4096 } });
  sdkReady = recheck.stdout.indexOf("10.") >= 0 || recheck.stdout.indexOf("8.") >= 0;
}
if (!sdkReady) throw new Error("SDK 安装后仍不可用，无法继续（请人工处理后再跑）");

// git 提交身份（机器全局 gitconfig 无 user.name/email，不配则所有 commit 必败）——仓库本地配置；-C 锚定 REPO，不依赖 cwd
await world.run("git", ["-C", REPO, "config", "user.name", GIT_NAME], { output: { tail: 512 } });
await world.run("git", ["-C", REPO, "config", "user.email", GIT_EMAIL], { output: { tail: 512 } });

// 分支守卫：确保落在 workflow/v1.0-auto，绝不让卡级提交落到 main
await world.run("git", ["-C", REPO, "checkout", "-b", "workflow/v1.0-auto"], { output: { tail: 1024 } });
let br = await world.run("git", ["-C", REPO, "branch", "--show-current"], { output: { tail: 256 } });
if (br.stdout.trim() !== "workflow/v1.0-auto") {
  await world.run("git", ["-C", REPO, "checkout", "workflow/v1.0-auto"], { output: { tail: 1024 } });
  br = await world.run("git", ["-C", REPO, "branch", "--show-current"], { output: { tail: 256 } });
}
if (br.stdout.trim() !== "workflow/v1.0-auto") throw new Error("无法进入工作分支 workflow/v1.0-auto，中止（防止提交落到 main）");

// 空基线提交：让每张卡（含 t0）都走 --from/--to 区间评审，绕开 root commit 无 parent 的语义坑
await world.run("git", ["-C", REPO, "commit", "--allow-empty", "-m", "chore: auto baseline (zero-custody run)"], { output: { tail: 1024 } });
log("构建环境就绪：分支 workflow/v1.0-auto，提交身份已配置，基线已落位");

// ═══ 阶段二：逐卡施工（串行：共享同一 git 工作树与构建产物，无法安全并发写） ═══

const ticketReports: TicketReport[] = [];
let t0Ok = true;
const rangeStart = await revParseHead();

for (const t of TICKETS) {
  if (!t0Ok) {
    ticketReports.push({ id: t.id, status: "skipped", summary: "骨架卡未收口，后续卡未派工", gates: "全部未执行" });
    report({ id: t.id, status: "skipped", goal: t.goal }, "tickets");
    continue;
  }

  report({ id: t.id, status: "running", goal: t.goal }, "tickets");
  log(`派卡 ${t.id}：${t.goal}`);

  // —— 规划 ——
  phase("规划蓝图任务卡");
  let plan = normalizePlan(
    await planner.ask<Plan>(
      `任务卡 ${t.id}（工作区 ${REPO}，分支 workflow/v1.0-auto）：${t.goal}\n` +
        `改动面：${JSON.stringify(t.scope)}\n验收标准：${JSON.stringify(t.acceptance)}\n定向测试建议：${t.testHint}\n\n` +
        "先读蓝图对应章节与仓库现状，产出施工方案。方案要落到具体文件与测试切片，验收逐条映射到做法。",
    ),
  );

  // —— 调度席裁决（确定性结构裁决）→ 对抗审查（规矩 4：缺口闭合才能执行） ——
  phase("对抗审查施工方案");
  let verdict: AdversarialVerdict = { approved: false, gaps: [{ severity: "blocker", problem: "未审查", evidence: "", suggestion: "" }], restated: "" };
  let planApproved = false;
  for (let round = 1; round <= 3; round++) {
    const mapped = plan.acceptanceMap.length >= t.acceptance.length;
    const structural = plan.steps.length > 0 && plan.files.length > 0 && mapped;
    const decisionNote = `调度席裁决记录（确定性结构裁决）：步骤 ${plan.steps.length} 条、文件 ${plan.files.length} 个、验收映射 ${plan.acceptanceMap.length}/${t.acceptance.length} 条 → 结构完整性${structural ? "通过" : "不通过"}。`;
    log(`${t.id} 裁决：${decisionNote}`);
    verdict = normalizeAdversarial(
      await adversary.ask<AdversarialVerdict>(
        `执行裁定包——任务卡 ${t.id} + 施工方案 + 调度席裁决记录如下。查漏补缺，找反例：\n` +
          `【调度席裁决记录】${decisionNote}\n【任务卡】${JSON.stringify(t)}\n【施工方案】${JSON.stringify(plan)}\n\n` +
          "对着真实仓库核对：验收是否漏项、步骤是否可执行、测试是否真能锁住行为、蓝图冲突是否已声明。先复述要点，再列缺口。",
      ),
    );
    const blockers = verdict.gaps.filter((g) => g.severity === "blocker");
    log(`${t.id} 对抗审查第 ${round} 轮：approved=${verdict.approved}，blocker ${blockers.length} 条`);
    if (verdict.approved && blockers.length === 0 && structural) {
      planApproved = true;
      break;
    }
    if (round < 3) {
      plan = normalizePlan(
        await planner.ask<Plan>(
          `对抗审查/裁决对方案提出缺口（任务卡 ${t.id}）：${JSON.stringify(verdict.gaps)}\n` +
            (structural ? "" : "另：方案结构不完整（验收映射/步骤/文件有缺项），先补齐。\n") +
            `原方案：${JSON.stringify(plan)}\n逐条闭合缺口后重出完整方案（不是只写补丁）。`,
        ),
      );
    }
  }

  if (!planApproved) {
    ticketReports.push({ id: t.id, status: "blocked", summary: `对抗审查 3 轮后仍有 blocker：${JSON.stringify(verdict.gaps.filter((g) => g.severity === "blocker"))}`, gates: "未施工（方案未过审）" });
    report({ id: t.id, status: "blocked", goal: t.goal }, "tickets");
    if (t.id === "t0") t0Ok = false;
    continue;
  }

  // —— 施工 ——
  phase("实现者按卡施工");
  const baseSha = await revParseHead();
  let impl = normalizeImpl(
    await implementer.ask<ImplReport>(
      `裁定包已过对抗审查，按方案施工（任务卡 ${t.id}）：${JSON.stringify(t)}\n【施工方案】${JSON.stringify(plan)}\n\n` +
        "TDD 施工（先红后绿）。施工结束前自己完成卡级本地提交（带卡号）。完成后报告：改动文件清单、摘要、过滤测试命令与结果、提交信息。",
    ),
  );
  let tipSha = await ensureCommitted(impl.changedFiles, t.scope, `${t.id}: ${impl.commitMessage}`);
  if (tipSha === baseSha) {
    ticketReports.push({ id: t.id, status: "blocked", summary: "施工未落地（无提交、无改动可兜底），无法进入评审", gates: "build/test 待定，无提交" });
    report({ id: t.id, status: "blocked", goal: t.goal }, "tickets");
    if (t.id === "t0") t0Ok = false;
    continue;
  }

  // —— 确定性门禁（行为层） ——
  phase("构建与测试门禁");
  let gate = await runBuildTest();
  for (let round = 1; round <= 2 && !gate.passed; round++) {
    log(`${t.id} 门禁 ${gate.stage} 失败，派修第 ${round} 轮`);
    const tipBefore = await revParseHead(); // 实现者会自己提交，基线必须在 ask 之前取
    impl = normalizeImpl(
      await implementer.ask<ImplReport>(
        `门禁 ${gate.stage} 失败（任务卡 ${t.id}）：\n${gate.tail}\n\n修复后自己提交并重报改动与自测。禁止为过测试削弱断言。`,
      ),
    );
    tipSha = await ensureCommitted(impl.changedFiles, t.scope, `${t.id}: 门禁修复`);
    if (tipSha === tipBefore) log(`${t.id} 门禁修复轮无新提交（实现者未提交且无改动可兜底）`);
    gate = await runBuildTest();
  }
  if (!gate.passed) {
    ticketReports.push({ id: t.id, status: "blocked", summary: `门禁 ${gate.stage} 3 轮未过`, gates: `build/test：${gate.stage} 红` });
    report({ id: t.id, status: "blocked", goal: t.goal }, "tickets");
    if (t.id === "t0") t0Ok = false;
    continue;
  }

  // —— 评审第一遍：阿里 OCR（规矩 5） ——
  phase("评审第一遍：阿里OCR");
  // 修复未落地时用该标志短路本卡：避免同一卡重复记 blocked，也避免白跑 matt 评审与回归门禁
  let ticketBlocked = false;
  tipSha = await revParseHead();
  let ocrRun = await safeRunOcr(ocrReviewArgs(baseSha, tipSha), 900000);
  let ocrV = normalizeOcrVerdict(
    await ocrVerifier.ask<OcrVerdict>(
      `阿里 OCR 第一遍已执行（任务卡 ${t.id}，范围 ${baseSha.slice(0, 8)}..${tipSha.slice(0, 8)}，exit ${ocrRun.exitCode}）。stdout（截断）：\n${ocrRun.stdout.slice(0, 48000)}\nstderr：\n${ocrRun.stderr.slice(0, 2000)}\n\n` +
        "逐条辨伪：核实为真的分 mustFix/minor，核不实的进 hallucinated 并写理由；工具失败/盲区/疑覆盖不全写进 note。证据只认 file:line。",
    ),
  );
  for (let round = 1; round <= 2 && ocrV.mustFix.length > 0; round++) {
    log(`${t.id} OCR mustFix ${ocrV.mustFix.length} 条，派修第 ${round} 轮`);
    const tipBeforeFix = await revParseHead(); // 实现者会自己提交，基线必须在 ask 之前取
    impl = normalizeImpl(
      await implementer.ask<ImplReport>(
        `OCR 第一遍核实为真的必修项（任务卡 ${t.id}）：${JSON.stringify(ocrV.mustFix)}\n修复并自己提交（带卡号）。修完重报改动清单与自测。`,
      ),
    );
    tipSha = await ensureCommitted(impl.changedFiles, t.scope, `${t.id}: OCR修复`);
    if (tipSha === tipBeforeFix) {
      ticketReports.push({ id: t.id, status: "blocked", summary: "OCR 必修项修复未落地（无提交、无改动），无法闭环", gates: `OCR mustFix ${ocrV.mustFix.length} 条残留且修复未落地` });
      report({ id: t.id, status: "blocked", goal: t.goal }, "tickets");
      if (t.id === "t0") t0Ok = false;
      ticketBlocked = true;
      break;
    }
    // 全区间复扫（不是只扫修复 diff）：未修掉的旧问题必须重新出现，防"空 diff 假清零"
    ocrRun = await safeRunOcr(ocrReviewArgs(baseSha, tipSha), 900000);
    ocrV = normalizeOcrVerdict(
      await ocrVerifier.ask<OcrVerdict>(
        `修复后全区间复扫（任务卡 ${t.id}，exit ${ocrRun.exitCode}）。上一轮 mustFix：${JSON.stringify(ocrV.mustFix)}\nstdout（截断）：\n${ocrRun.stdout.slice(0, 48000)}\nstderr：\n${ocrRun.stderr.slice(0, 2000)}\n\n` +
          "同口径辨伪，并逐条核对上一轮 mustFix 的闭合状态；未闭合的留在 mustFix。",
      ),
    );
  }
  if (ticketBlocked) continue;
  const finalTip = await revParseHead();

  // —— 评审第二遍：matt review（规矩 5） ——
  phase("评审第二遍：matt review");
  let matt = normalizeMattFindings(
    await mattReviewer.ask<MattFindings>(
      `对任务卡 ${t.id} 的改动做第二遍评审（双轴）。范围 ${baseSha.slice(0, 8)}..${finalTip.slice(0, 8)}（分支 workflow/v1.0-auto，可用 git diff 自己看）。` +
        `任务卡：${JSON.stringify(t)}\nOCR 第一遍结论：mustFix=${JSON.stringify(ocrV.mustFix)}，minor=${JSON.stringify(ocrV.minor)}\n\n` +
        "双轴逐项过：Standards 轴看规范与工程底线，Spec 轴对着验收逐条核。verdict=pass|revise。",
    ),
  );
  for (let round = 1; round <= 2 && matt.verdict === "revise"; round++) {
    log(`${t.id} matt 评审 ${matt.findings.length} 条待修，派修第 ${round} 轮`);
    const tipBeforeFix = await revParseHead(); // 实现者会自己提交，基线必须在 ask 之前取
    impl = normalizeImpl(
      await implementer.ask<ImplReport>(
        `matt 评审第二遍待修项（任务卡 ${t.id}）：${JSON.stringify(matt.findings)}\n修复并自己提交，重报改动与自测。`,
      ),
    );
    tipSha = await ensureCommitted(impl.changedFiles, t.scope, `${t.id}: matt修复`);
    if (tipSha === tipBeforeFix) {
      ticketReports.push({ id: t.id, status: "blocked", summary: "matt 待修项修复未落地（无提交、无改动），无法闭环", gates: `matt ${matt.findings.length} 条残留且修复未落地` });
      report({ id: t.id, status: "blocked", goal: t.goal }, "tickets");
      if (t.id === "t0") t0Ok = false;
      ticketBlocked = true;
      break;
    }
    matt = normalizeMattFindings(
      await mattReviewer.ask<MattFindings>(
        `修复后复审（任务卡 ${t.id}）：${JSON.stringify(matt.findings)}\n自己重读代码逐条确认已闭合，重新给 verdict；未闭合的留在 findings。`,
      ),
    );
  }
  if (ticketBlocked) continue;

  // —— 回归门禁 ——
  phase("回归门禁");
  const regression = await runBuildTest();

  // 收口判定（规矩 5 缺一不可）：回归绿 + OCR 清零且工具成功 + matt pass
  const ocrToolOk = ocrRun.exitCode === 0;
  const done = regression.passed && ocrToolOk && ocrV.mustFix.length === 0 && matt.verdict === "pass";
  if (!done) {
    let why = "";
    if (!regression.passed) why = `回归门禁 ${regression.stage} 红`;
    else if (!ocrToolOk) why = `OCR 工具异常（exit ${ocrRun.exitCode}），第一遍评审未完成`;
    else if (ocrV.mustFix.length > 0) why = `OCR mustFix 残留 ${ocrV.mustFix.length} 条未清零`;
    else if (matt.verdict === "revise") why = `matt 评审残留 ${matt.findings.length} 条未修`;
    ticketReports.push({ id: t.id, status: "blocked", summary: why, gates: `build/test ${regression.passed ? "绿" : regression.stage + " 红"}；OCR ${ocrToolOk ? (ocrV.mustFix.length === 0 ? "清零" : `残留${ocrV.mustFix.length}`) : "工具异常"}；matt ${matt.verdict}` });
    report({ id: t.id, status: "blocked", goal: t.goal }, "tickets");
    if (t.id === "t0") t0Ok = false;
    continue;
  }

  ticketReports.push({
    id: t.id,
    status: "done",
    summary: `四层收口全绿：${impl.summary.split("\n")[0]}`,
    gates: `build/test 绿；OCR 清零（幻觉 ${ocrV.hallucinated.length} 条已记录，note：${ocrV.note}）；matt pass；回归绿`,
  });
  report({ id: t.id, status: "done", goal: t.goal }, "tickets");
  log(`${t.id} 收口完成`);
}

// ═══ 阶段三：集成收口 ═══

let rangeEnd = await revParseHead();
const leftoverMustFix: string[] = [];
const leftoverMinor: string[] = [];
let integrationNote = "";
let integrationRescanExit = -1;

phase("集成评审第一遍：阿里OCR 全量扫描");
const scanRun = await safeRunOcr([OCRJS, "scan", "--repo", REPO, "--audience", "agent", "-f", "json", "--exclude", "**/bin/**,**/obj/**,**/.zcode/**"], 1800000);
const scanV = normalizeOcrVerdict(
  await ocrVerifier.ask<OcrVerdict>(
    `集成评审第一遍：阿里 OCR 全量扫描已执行（exit ${scanRun.exitCode}）。stdout（截断）：\n${scanRun.stdout.slice(0, 48000)}\nstderr：\n${scanRun.stderr.slice(0, 2000)}\n\n` +
      "只关注跨文件/跨卡问题（架构、接口缝、配置一致性）；逐卡细节已评审过，不要重复报。同口径辨伪。",
  ),
);
if (scanV.mustFix.length > 0) {
  const tipBeforeFix = await revParseHead(); // 实现者会自己提交，基线必须在 ask 之前取
  const intFix1 = normalizeImpl(
    await implementer.ask<ImplReport>(`集成扫描必修项：${JSON.stringify(scanV.mustFix)}\n修复并自己提交，重报改动。`),
  );
  await ensureCommitted(intFix1.changedFiles, ["src/", "tests/", "docs/", "README.md", "LenovoFanGuard.sln", ".github/"], "integration: OCR修复");
  const tipAfterFix = await revParseHead();
  if (tipAfterFix !== tipBeforeFix) {
    const rescan = await safeRunOcr(ocrReviewArgs(rangeEnd, tipAfterFix), 900000);
    integrationRescanExit = rescan.exitCode;
    const rescanV = normalizeOcrVerdict(
      await ocrVerifier.ask<OcrVerdict>(`集成修复后复核（exit ${rescan.exitCode}）：\n${rescan.stdout.slice(0, 32000)}\n同口径辨伪；上一轮 mustFix：${JSON.stringify(scanV.mustFix)}`),
    );
    leftoverMustFix.push(...rescanV.mustFix);
    leftoverMinor.push(...rescanV.minor);
    integrationNote = rescanV.note;
  } else {
    leftoverMustFix.push(...scanV.mustFix);
    integrationNote = "集成修复未落地（无提交），必修项按残留计";
  }
} else {
  leftoverMinor.push(...scanV.minor);
  integrationNote = scanV.note;
}

phase("集成评审第二遍：matt 全量评审");
rangeEnd = await revParseHead(); // 集成 OCR 修复产生的提交必须落在被审区间内
let integrationVerdict = normalizeMattFindings(
  await integrationReviewer.ask<MattFindings>(
    `集成第二遍评审（双轴，只看跨卡缝）：分支 workflow/v1.0-auto，范围 ${rangeStart.slice(0, 8)}..${rangeEnd.slice(0, 8)}。` +
      "架构一致性、接口缝、配置一致性、README/文档与实现相符度。verdict=pass|revise。",
  ),
);
for (let round = 1; round <= 2 && integrationVerdict.verdict === "revise"; round++) {
  log(`集成评审 ${integrationVerdict.findings.length} 条待修，派修第 ${round} 轮`);
  const tipBeforeFix = await revParseHead(); // 实现者会自己提交，基线必须在 ask 之前取
  const intFix2 = normalizeImpl(
    await implementer.ask<ImplReport>(`集成评审待修项：${JSON.stringify(integrationVerdict.findings)}\n修复并自己提交，重报改动。`),
  );
  await ensureCommitted(intFix2.changedFiles, ["src/", "tests/", "docs/", "README.md", "LenovoFanGuard.sln", ".github/"], "integration: 集成修复");
  const tipAfterFix = await revParseHead();
  if (tipAfterFix === tipBeforeFix) {
    integrationVerdict = { verdict: "revise", findings: [...integrationVerdict.findings, "（修复未落地：无提交）"], observations: integrationVerdict.observations };
    break;
  }
  integrationVerdict = normalizeMattFindings(
    await integrationReviewer.ask<MattFindings>(
      `修复后复审：${JSON.stringify(integrationVerdict.findings)}\n自己重读代码确认闭合，重新给 verdict；未闭合的留在 findings。`,
    ),
  );
}

phase("单文件发布验证");
let pubExit = -1;
let pubTail = "";
try {
  const pub = await world.run("dotnet", ["publish", APP_PROJ, "-c", "Release", "-r", "win-x64", "--self-contained", "true", "-p:PublishSingleFile=true", "-o", "D:/3-huancun/lenovo-fan-guard-build"], { timeoutMs: 900000, output: { tail: 8192 } });
  pubExit = pub.exitCode;
  pubTail = (pub.stderr + "\n" + pub.stdout).slice(-1500);
} catch (e) {
  pubTail = "publish 命令异常（超时/拉起失败）：" + String(e);
}
const finalGate = await runBuildTest();

// publish 失败回写 t9（集成阶段回写，卡状态不撒谎）
if (pubExit !== 0) {
  for (let i = 0; i < ticketReports.length; i++) {
    if (ticketReports[i].id === "t9" && ticketReports[i].status === "done") {
      ticketReports[i] = { id: "t9", status: "blocked", summary: ticketReports[i].summary + "；publish 集成验证失败（已回写）", gates: ticketReports[i].gates + `；publish exit=${pubExit}` };
    }
  }
  report({ id: "t9", status: "blocked", goal: "CI 与发布收口（publish 失败回写）" }, "tickets");
}

phase("最终报告与独立审读");
const doneCount = ticketReports.filter((r) => r.status === "done").length;
const blockedList = ticketReports.filter((r) => r.status === "blocked");
const gateLine = finalGate.passed ? "最终门禁 build/test 绿" : `最终门禁 ${finalGate.stage} 红（未放行）`;
const draft = asString(
  await reportWriter.ask<string>(
    `写交付报告（Markdown）。施工流水：${JSON.stringify(ticketReports)}\n` +
      `集成评审：OCR mustFix 残留=${JSON.stringify(leftoverMustFix)}，minor=${JSON.stringify(leftoverMinor)}，备注=${integrationNote}；matt=${JSON.stringify(integrationVerdict)}\n` +
      `发布验证：dotnet publish exit=${pubExit}${pubExit === 0 ? "" : "（尾部：" + pubTail + "）"}；${gateLine}\n` +
      "结论先行；写清验证了什么（命令级）、没覆盖什么、放行命令。注意：main 分支尚未出生，放行命令是 `git checkout -b main workflow/v1.0-auto`（把 main 建在施工 tip）；push/打 tag 由本人点头后另做。报告要用大白话，不许粉饰：拦截的卡、残留项、未验证项照实写。",
  ),
);
const critique = asString(await reportReader.ask<string>(`只凭这份报告文本挑毛病（哪里没说清、哪里主张没证据、本人接下来会问什么）：\n${draft}`));
let finalReport = asString(await reportWriter.ask<string>(`按审读意见修订报告，其余保持：\n意见：${critique}\n原稿：${draft}`));

try {
  await artifact.markdown("report", finalReport, {
    title: "lenovo-fan-guard 零托管施工报告",
    description: "十个任务卡的收口记录、双通道评审结论、放行命令。",
    primary: true,
  });
} catch {
  // 发布拒绝（超限/缺存储）→ 让撰写员落盘文件再发 artifact.file，绝不让报告只活在会话里
  await reportWriter.ask<string>(`报告发布失败。把报告全文原样写入 out/施工报告.md（用文件工具写；目录不存在先建），返回写入路径。\n报告全文：\n${finalReport}`);
  try {
    await artifact.file("report-file", "out/施工报告.md", { title: "lenovo-fan-guard 零托管施工报告（文件版）", description: "markdown 发布失败时的落盘副本，内容与报告一致。" });
  } catch {
    // 双重失败：报告仍在下方 return 里交付
    log("artifact 发布双重失败，报告以 return 值交付");
  }
}

const result: WorkflowReport = {
  conclusion:
    `零托管施工${finalGate.passed ? "完成" : "结束但未放行（最终门禁红）"}：${doneCount}/${TICKETS.length} 张任务卡收口` +
    (blockedList.length > 0 ? `，${blockedList.length} 张被拦截（${blockedList.map((b) => b.id).join(", ")}）` : "，无拦截") +
    `。全部工作在 workflow/v1.0-auto 分支，未 push、未打 tag。`,
  findings: [
    ...blockedList.map((b) => ({
      where: b.id,
      what: b.summary,
      evidence: b.gates,
      status: "verified" as const,
      severity: "high" as const,
    })),
    ...(finalGate.passed ? [] : [{
      where: "集成",
      what: `最终门禁 ${finalGate.stage} 红，未放行`,
      evidence: finalGate.tail.slice(0, 500),
      status: "verified" as const,
      severity: "high" as const,
    }]),
    ...(integrationVerdict.verdict === "revise"
      ? integrationVerdict.findings.map((f) => ({
          where: "集成评审",
          what: f,
          evidence: "集成 matt 评审（双轴）",
          status: "unconfirmed" as const,
          severity: "medium" as const,
        }))
      : []),
    ...leftoverMustFix.map((f) => ({
      where: "集成扫描",
      what: f,
      evidence: "阿里 OCR 全量扫描 + 核实员辨伪",
      status: "unconfirmed" as const,
      severity: "medium" as const,
    })),
    ...leftoverMinor.map((f) => ({
      where: "集成扫描",
      what: f,
      evidence: "阿里 OCR 全量扫描",
      status: "unconfirmed" as const,
      severity: "low" as const,
    })),
  ],
  verified: [
    `四层收口全绿 ${doneCount} 张卡（每张：build/test 门禁 → 阿里 OCR 第一遍(node 直跑 ocr.js) → matt 第二遍 → 回归门禁，退出码判定）`,
    `dotnet publish 单文件验证 exit=${pubExit}（产物在 D:/3-huancun/lenovo-fan-guard-build，仅本地验证，未发布）`,
    gateLine,
  ],
  notCovered: [
    "实机硬件验证（EnergyDrv 真 IOCTL / LibreHardwareMonitor 需管理员）：跑不了的场景已按规则记录，不虚构",
    "UI 手动体验（托盘交互、护屏手感）：需本人实机过一遍",
    "push / 打 tag / GitHub Actions 实跑：按 git-floor 与规矩 1 停在本地，放行命令见报告",
    `git 提交身份为自动化占位（${GIT_NAME}），推送前本人可重写作者`,
    isNoNote(integrationNote) ? "" : `OCR 备注：${integrationNote}`,
    ...(scanRun.exitCode !== 0 ? [`集成 OCR 全量扫描失败（exit ${scanRun.exitCode}），第一遍评审未完成`] : []),
    ...(integrationRescanExit >= 0 && integrationRescanExit !== 0 ? [`集成 OCR 修复后复核失败（exit ${integrationRescanExit}），修复闭环未经 OCR 复核`] : []),
  ].filter((s) => s !== ""),
};
return result;

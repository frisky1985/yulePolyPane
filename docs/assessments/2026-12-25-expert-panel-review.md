# PolyPane 专家检视：ASPICE 工具专家 × 项目管理工具专家

- 日期：2026-12-25
- 被测版本：v2.18.0
- 范围：追溯工作台（Process 视图）；Files 视图仅作为「打开项目的入口」被提及
- 方法：两位专家人设按同一组 10 个任务脚本走查代码与交付物，逐条给证据；不做真人用户测试，结论可被证据推翻
- 前置阅读：`docs/assessments/2026-12-25-usage-friendliness.md`（角色价值链视角，已由 v2.11–v2.18 收口）

## 1. 判断

| 专家 | 学习成本评级 | 强项 | 主要阻力 |
| --- | --- | --- | --- |
| E1 ASPICE 工具行业专家 | 6.5 / 10（可辩护性够，可解释性不足） | 判定口径、证据导出、缺口定位到 ID | 门禁为什么禁用没说清、判定边界只在导出物里、缺口不可筛 |
| E2 项目管理工具专家 | 5.5 / 10（功能密度高，激活路径缺） | 命令面板、保存视图、导入即用 | 首启无引导、一列到底的信息架构、术语零解释 |

一句话共识：**能力已经不是短板，学习成本集中在「入口、命名、下一步」。**

## 2. 评审方法

### 2.1 人设

| 人设 | 背景设定 | 追问方式 |
| --- | --- | --- |
| E1 | 做过 DOORS / Polarion / Codebeamer 类工具的流程落地，也做过 ASPICE 评估陪审 | 「这条结论在评估现场站得住吗？证据在哪？边界写清了吗？」 |
| E2 | 做过 Jira / Azure DevOps / Linear / 飞书项目 的导入与推广 | 「新人多久能拿到第一个可用结果？第三步该点哪里？这个词他认识吗？」 |

### 2.2 任务脚本

10 个固定脚本，每条记录步数、卡点、是否需要读代码或文档才走得通（实测按界面元素与命令链推算，不含等待时间）。

### 2.3 评分维度

可发现性、术语负担、步数、可恢复性、证据可信度、可扩展性（条目 ×10 时是否还成立）。

## 3. 任务脚本结果

| # | 任务 | E1 步数/卡点 | E2 步数/卡点 |
| --- | --- | --- | --- |
| 1 | 从 0 到一个能看的追溯图 | 4 步，无卡点（示例项目够用） | 6 步，卡在「空状态那段 JSON 要不要照抄」 |
| 2 | 接入已有 Excel 追溯表 | 3 步，卡在导入后不知道「还差什么」 | 4 步，卡在 `Infer links` 开关含义 |
| 3 | 找一条需求的上下游并判断缺口 | 2 步（左树 → SELECTED ITEM），缺口要另看 `!` 徽标 | 4 步，表格无缺口列，只能肉眼扫 |
| 4 | 改一处追溯并确认生效 | 3 步，改完靠 `StatusText` 一行反馈 | 3 步，无「已保存」的明确确认 |
| 5 | 冻结基线并导出评审包 | 5 步；`Freeze baseline` 灰掉时**没有说明缺什么** | 7 步，卡在为什么不能点 |
| 6 | 审核员只看导出物抽样核对 | 2 步（Scope/Gaps/Evidence 三页齐） | 3 步，能看懂但不理解 `Ready` 的定义 |
| 7 | 新增硬件条目并让 HWE 参与判定 | 3 步，卡在 `HWE.2` 该连谁（规则只在导出物 Scope 页） | 5 步，术语全陌生 |
| 8 | 接入飞书/GitLab 只读同步 | 4 步，对账结果可读 | 5 步，`reconcile` 是什么不知道 |
| 9 | 提交审批并处理驳回 | 4 步，状态机清楚 | 5 步，角色与令牌概念要读文档 |
| 10 | 两个月后回来恢复上下文 | 2 步（保存视图 + 基线），好 | 3 步，找不到「上次看到哪」 |

## 4. E1：ASPICE 工具专家的五条结论

**E1-1 判定口径可辩护，门禁却不可解释。**
`CanFreezeBaseline` 要求「图非空 + 无错误级诊断 + 所有受管文档已批准」（`src/PolyPane.App/ViewModels/TraceExplorerViewModel.cs` L2493-L2495）。界面只把按钮变灰，原因文本写在 `BaselineStatusText`（`TraceExplorerView.axaml` L1459），但只有点过之后才会出现。评估现场最常见的追问是「为什么不能冻结」，工具必须当场回答缺哪一项。

**E1-2 覆盖范围已经显性，但只在导出物里显性。**
`Scope` 页声明「15 of 21 processes」，并列出 MAN/SUP 是过程级、无条目追溯规则（`TraceReviewEvidence.ScopeStatement`）。工作台上没有任何对应入口。工程师被审核员问「HWE 为什么没判」时，要打开导出包才能回答——这等于把可辩护性锁在交付物里。

**E1-3 缺口看得见、筛不出来。**
表格每行有 `GapBadge`（`TraceExplorerView.axaml` L512-L520），但 8 个表头只有 ID/Kind/Title/Process/Owner/Status/Result/Verification（同文件 L486-L495），`TraceTableQuery` 也只有 `Search/Kind/Process/Column/Descending`。诊断列表是平铺的，没有按过程分组。审核抽样标准的动作是「按过程看缺口」，现在只能肉眼扫 260px 高的列表。

**E1-4 同一件事有三个名字。**
左栏导航叫 `Process`（`MainWindow.axaml` L235-L239），页面标题叫 `Trace Explorer`（`TraceExplorerView.axaml` L179），视图切换里又有 `Trace matrix`（同文件 L371）。`Process` 在 ASPICE 语境里是 VDA 过程（SYS.2、SWE.3），把它同时用作「追溯视图」的名字，会让评估对话每次都先做一次术语对齐。

**E1-5 证据链有一半，人这一半缺失。**
关系有声明来源 `file:line`（v2.11 的 `Evidence` 页），条目有 `status` 枚举，但没有「谁在何时因何关闭这条缺口」。审核员问「这条为什么算通过」时，工具答的是「状态是 approved」，不是「张三在评审会 R-014 上批准」。

## 5. E2：项目管理工具专家的五条结论

**E2-1 首启没有激活路径，而且示例是旧语法。**
空状态是三件东西：标题、一句 `Scan a folder to find polypane trace blocks.`（`TraceExplorerViewModel.cs` L60）、一段手写 JSON，加一个按钮（`TraceExplorerView.axaml` L2135-L2159）。这段 JSON 用的还是 v2.12 之前的 `links:[{type,target}]`（L2151），而工具早已支持 `links:["SWEREQ-001 allocated_to"]`。新人照抄的第一段声明就是最啰嗦的版本——学习成本被示例自己抬高。

**E2-2 信息架构是「一列到底」。**
左列 9 张卡（COVERAGE、FEISHU、DOCS、GITLAB、TEAM、APPROVALS、SELECTED ITEM、ATTRIBUTES、DOCUMENT），右列 8 张卡（AUTHORING、BASELINE、REVIEW EXPORTS、XLSX TEMPLATE、RULES、TEMPLATES、AUDIT、ACTIVITY），全部同权重平铺，滚动条就是导航（`TraceExplorerView.axaml` L536、L1350）。对标 Jira/Linear：同样密度的信息会被拆成 tab 或可折叠 section。

**E2-3 工具栏按实现史排序，不按任务序。**
`Feishu sync` 排在 `+ Item`、`Import`、`Scan folder` 之前（`TraceExplorerView.axaml` L196-L212）。第一次打开时最显眼的位置给了一个多数人没配置过的集成。

**E2-4 扫描完成后没有「下一步」。**
扫描结束只更新 `SummaryText`（`5 items · 4 links · 1 gaps`），不告诉用户该先看缺口还是先冻结基线。项目管理类工具在这里会给一条 checklist 或一个 primary next action。

**E2-5 术语零解释，唯一入口还要求记语法。**
`tailoring`、`reconciliation`、`baseline`、`suspect`、`ReqIF` 在界面上没有任何 tooltip 或帮助（全仓 grep `Glossary|HelpCommand|ShowHelp` 无命中）。Ctrl+K 面板存在（`MainWindow.axaml.cs` L168-L179），但提示文案本身就是记忆负担：`Command, item id, 'view <name>' or 'search <text>'...`（`TraceExplorerView.axaml` L2201）。

## 6. 共识与分歧

**共识（直接进 P0）**

1. 学习成本不在功能，在入口与命名。
2. 「先看见成果」比「先理解模型」有效：示例项目是最短路径，却同时埋在工具栏和空状态里。
3. 需要一个「下一步做什么」的引导，而不是让用户从数字里自己推断。

**分歧与取舍**

| 议题 | E1 | E2 | 取舍 |
| --- | --- | --- | --- |
| 先补什么 | 判定边界与门禁解释 | 首次引导与术语 | 同一个版本里都做：引导解决「不敢点」，门禁解释解决「点了没用」 |
| 是否要 tab 化 | 不需要，评估要一屏看全 | 需要，密度太高 | 用「折叠分组 + 默认收起」折中，不做 tab |
| 术语表位置 | 应进导出物（审核员看得到） | 应进产品（工程师看得到） | 本轮进产品；导出物的 Scope 声明已在 v2.17 具备 |

## 7. 摩擦点清单

| 编号 | 现象 | 证据 | 影响 | 频率 |
| --- | --- | --- | --- | --- |
| F1 | 空状态示例是旧语法 | `TraceExplorerView.axaml` L2151 | 新人照抄最啰嗦写法 | 每次首次使用 |
| F2 | 空状态只有一个按钮，无三步路径 | 同文件 L2135-L2159 | 不知道还能「导入 Excel」「打开已有项目」 | 每次首次使用 |
| F3 | 冻结按钮禁用无原因 | `TraceExplorerViewModel.cs` L2493-L2495 | 以为工具坏了 | 每个新项目 |
| F4 | 表格无缺口列/筛选 | `TraceExplorerView.axaml` L486-L495、`TraceTableQuery` | 审核抽样靠肉眼 | 每次评估 |
| F5 | 判定边界只在导出物 | `TraceReviewEvidence.ScopeStatement` | 现场答不出「为什么没判 HWE」 | 每次评估 |
| F6 | 一列 17 张卡平铺 | 同文件 L536、L1350 | 找不到 RULES/TEMPLATES | 每天 |
| F7 | `Process`/`Trace` 混用 | `MainWindow.axaml` L235、`TraceExplorerView.axaml` L179、L371 | 术语对齐成本 | 每次沟通 |
| F8 | 无术语表/帮助入口 | 全仓 grep 无命中 | 新人必须读文档 | 每次培训 |
| F9 | 工具栏首位是未配置的集成 | `TraceExplorerView.axaml` L196-L212 | 首屏误导 | 每次首次使用 |
| F10 | 扫描后无下一步建议 | `SummaryText` 只报数字 | 停在原地 | 每次扫描 |
| F11 | 命令面板提示要求记语法 | 同文件 L2201 | 面板用不起来 | 偶尔 |
| F12 | 条目关闭无理由/无责任人闭环 | `status` 仅枚举 | 「为什么算通过」答不上 | 每次评估 |

## 8. 优化建议

### P0（本轮落地）

| 编号 | 建议 | 解决 | 成本 |
| --- | --- | --- | --- |
| S1 | 空状态改三步入职卡（打开项目 / 试用示例 / 导入表格），示例换成现行短语法 | F1、F2 | App：VM 三个属性 + 空状态卡重写 |
| S2 | 「下一步做什么」提示条；冻结不可用时直接说明缺哪一项 | F3、F10 | App：一个提示属性 + 一个命令 + 禁用以外的原因文案 |
| S3 | 内置术语表（过程、baseline、tailoring、reconciliation、ReqIF…），命令面板补 `glossary` | F8、F11 | 新增 App 层静态表 + 一张折叠卡 |
| S4 | 导航 `Process` → `Trace`，tooltip 说明这是追溯工作台 | F7 | 一处文案 |

### P1（本轮落地）

| 编号 | 建议 | 解决 | 成本 |
| --- | --- | --- | --- |
| S5 | 左列集成卡（FEISHU/DOCS/GITLAB/TEAM/APPROVALS）与右列交付卡（AUTHORING/BASELINE/EXPORTS/XLSX/RULES/TEMPLATES）各自折叠，默认收起；活动日志单独一段 | F6 | App：三个 bool + 三个 Expander |

### P2（进 backlog，本轮不做）

| 编号 | 建议 | 解决 |
| --- | --- | --- |
| S6 | 表格加「只看缺口」筛选与缺口列排序 | F4 |
| S7 | 工作台内显示「判定边界」摘要（复用 `ScopeStatement` 的 15/21 与未覆盖说明） | F5 |
| S8 | 条目级评审结论：关闭理由 + 责任人 + 时间，进导出物 | F12 |
| S9 | 工具栏按任务序重排（Scan/Import 在前，集成在后） | F9 |

## 9. 与前一版评估的关系

`2026-12-25-usage-friendliness.md` 查的是**能力缺口**（能不能做），本文件查的是**学习成本**（能不能自己上手）。两版不冲突：

- 前一版的三个结构性偏差（写入语法、单向有损、覆盖不显性）已分别由 v2.12 / v2.13–v2.16 / v2.11+v2.17 收口。
- 本文件发现的 F1–F12 全部是「能力已在、入口不在」的问题，因此修复不需要动 Core 语义，只动 App 层。

## 10. 推进记录

| 版本 | 内容 | 设计稿 |
| --- | --- | --- |
| v2.19.0 | S1–S4：三步入职卡（现行短语法示例）、下一步提示（含冻结门禁原因）、内置术语表与 `glossary` 命令、导航去行话 | `docs/staging/specs/2026-12-25-first-run-and-glossary.md` |
| v2.20.0–v2.20.2 | S5：集成、交付、活动三段折叠，默认只留判定与条目区；段标题显示实时状态，`view assess` 一键回到判定区；新建条目/文档入口自动展开创作面板 | `docs/staging/specs/2026-12-25-progressive-disclosure.md` |
| v2.21.0 | F6 的后续：滚动预算——页面级滚动改为区域级（判定与清单常驻、两列各自滚动），判定卡可收起，嵌套列表滚动 14 → 3 | `docs/staging/specs/2026-12-26-scroll-budget.md` |

## 11. 方法边界

- 未做真人可用性测试，也未做 A/B；步数按界面元素与命令链推算。
- 两位专家是设定人设，不是真实访谈对象；结论的价值在于证据与可复算，不在于「专家说」。
- P2 项若与后续真实用户反馈冲突，以反馈为准。

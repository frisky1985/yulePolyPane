# 首次五分钟：入职卡、下一步提示与术语表

- 版本：v2.19.0
- 关联：[专家检视](../assessments/2026-12-25-expert-panel-review.md)（S1–S4）

## 1. 问题

专家检视的结论是「能力已在、入口不在」。四个具体证据：

- 空状态只有一句话 + 一段手写 JSON + 一个按钮，且那段 JSON 还是 v2.12 之前的 `links:[{type,target}]` 写法（`TraceExplorerView.axaml` 旧 L2151）。
- 扫描完成后只更新数字摘要，不告诉用户该点哪里。
- `Freeze baseline` 的禁用条件是「图非空 + 无错误诊断 + 文档全部批准」（`TraceExplorerViewModel.CanFreezeBaseline`），但界面上禁用即沉默。
- 左栏导航叫 `Process`，页面叫 `Trace Explorer`，视图里又有 `Trace matrix`；`tailoring`/`reconciliation`/`ReqIF` 没有任何解释。

## 2. 设计

### 2.1 三步入职卡

`TraceExplorerViewModel` 新增 `EmptyTitle`、`WelcomeSteps`（`ObservableCollection<WelcomeStepViewModel>`）；`WelcomeStepViewModel` 是「序号 + 标题 + 说明 + 命令」四元组，命令全部复用既有实现，不写新逻辑：

| 步 | 动作 | 复用的命令 |
| --- | --- | --- |
| 1 | Open a project folder | `SelectProjectFolderCommand` |
| 2 | Try the sample project | `CreateDemoCommand` |
| 3 | Bring your own table | `ImportCommand` |

空状态标题按状态分两种：未选文件夹 `Open a project folder`，已扫描但为空 `No trace items in this folder`；说明文字同步区分。示例改为现行短语法：

```
```polypane
{"id":"SYSREQ-001","kind":"SystemRequirement","links":["SWEREQ-001 allocated_to"]}
```
```

### 2.2 下一步提示

`NextStepText` / `HasNextStep` / `GoToNextStepCommand`，按图状态给一条可执行建议：

| 状态 | 文案 | `GoToNextStepCommand` |
| --- | --- | --- |
| 图为空 | 不显示（空状态已给三步） | 打开项目文件夹 |
| 有缺口 | `N gaps to close…` | 选中第一个有缺口的条目 |
| 无缺口、无基线、可冻结 | `No gaps. Next: freeze a baseline…` | 冻结基线 |
| 无缺口、无基线、不可冻结 | `No gaps. Next: clear what blocks the baseline freeze — <原因>.` | 不执行（原因已写明） |
| 有基线、未导出 | `Baseline frozen. Next: export the review package.` | 导出评审包 |
| 有基线、已导出 | `… hand the Gaps page to your auditor.` | 再导出一次 |

`FreezeBlockerText()` 把「错误诊断数」「未批准文档数」翻成人话——这是专家 E1 的 F3：禁用必须有原因。

刷新时机：`ApplyGraph` 末尾、`ScanAsync` 读完基线后、冻结成功后、导出成功后。

### 2.3 内置术语表

新增 `src/PolyPane.App/ViewModels/OnboardingViewModels.cs`：`TraceGlossaryEntry(Term, Meaning)` + 静态 `TraceGlossary.Entries`，覆盖 15 个过程（SYS.1–5、SWE.1–6、HWE.1–4）与 13 个概念（`polypane`、`kind`、`gap`、`suspect`、`Ready`、`baseline`、`evidence package`、`tailoring`、`reconciliation`、`scope`、`verification`、`result`、`ReqIF`）。

放在 App 层而不是 Core：这是界面文案，不是领域数据。

入口：右栏底部 `GLOSSARY` 折叠卡（`IsGlossaryExpanded` 双向绑定）；命令面板新增 `Glossary` 命令与 `glossary <term>` 前缀匹配。

### 2.4 导航去行话

`MainWindow.axaml` 左栏按钮 `Process` → `Trace`，tooltip 改为 `Trace workbench: SYS, SWE and HWE items, gaps and reviews`。内部 `IsProcessView`、`ProcessGroupViewModel`、左栏 `Processes` 分组保持不变——它们指的是 SPICE 过程本身，不是视图名。

## 3. 有意保留

- 工具栏按钮不重排（P2 的 S9），空状态与工具栏会同时出现 `Create demo`/`Import`，接受短期重复。
- 表格仍无「只看缺口」筛选（P2 的 S6），下一步提示只负责把用户带到第一个缺口。
- 术语表只覆盖追溯工作台，不含 Files 视图的文件操作。

## 4. 验收

- 空目录扫描：`EmptyTitle = No trace items in this folder`、`WelcomeSteps.Count = 3`、每步命令非空。
- 有缺口图：`HasNextStep = true`，`NextStepText` 含缺口数；执行 `GoToNextStepCommand` 后选中条目 `HasGaps = true`。
- 术语表覆盖 `TraceProcessValues.All` 的每一项。
- 全量 `dotnet test`：476 全绿（Core 470 + App 6）；`dotnet build`：0 警告。

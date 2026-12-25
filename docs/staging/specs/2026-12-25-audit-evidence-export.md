# 审核侧自助核验：导出证据页与覆盖范围声明

- 版本：v2.11.0
- 关联：[使用友好度评估](../assessments/2026-12-25-usage-friendliness.md) 改进项 2

## 1. 问题

评审包已经给出流程状态、矩阵、链路和覆盖率，但没有回答审核人员最常问的三件事：

- 这条关系凭什么存在？在哪个文件的哪一行？
- 这个缺口该找谁、规则原本要求什么？
- 这份结论覆盖了哪些过程，哪些根本没检查？

前两个问题只能打开 PolyPane 界面才能回答，第三个问题在界面上也不显性。

## 2. 设计

新增内部模块 `TraceReviewEvidence`，把三类事实从冻结基线推导出来，四个导出格式共用同一份数据。

### 2.1 覆盖范围（Scope）

- 21 个过程的固定清单：SYS.1-5、SWE.1-6、HWE.1-4、MAN.3、MAN.5、SUP.1、SUP.8、SUP.9、SUP.10。
- 每行标注 `Gap rules`（`yes`/`no`）、条目数、缺口数；未纳入规则的过程条目数与缺口数为基线中实际统计。
- 一句话声明写入导出元数据 `Coverage scope`：`Gap rules cover 11 of 21 processes (SYS.1-5, SWE.1-6). Not covered: HWE.1, …; items from those areas are listed as tables only.`

### 2.2 缺口（Gaps）

列：`ID / Kind / Title / Process / Owner / Status / Gap / Expected`。

- 数据源是 `TraceMatrix` 的单元格缺口，与界面矩阵完全一致，不另算。
- `Expected` 把诊断码翻译成规则要求：`MissingAllocation` → `outgoing allocated_to → …`，`MissingImplementation` → `outgoing implements → …`，`MissingVerification` → `outgoing verified_by → …`，`IsolatedNode` → `at least one incoming or outgoing link`；目标种类取自 `TraceProcessRules.Find(process, kind)`。
- 不引入严重度、不引入分数。

### 2.3 证据（Evidence）

列：`From / Relation / To / Link status / Declared in / From source / To source / Revisions`。

- 每条关系一行，`Declared in` 为关系来源（`markdown` 或连接器标签），两端的 `file:line` 取自节点源位置，`Revisions` 为两端修订与观察到的源修订。

### 2.4 落点

| 格式 | 落点 |
| --- | --- |
| XLSX | 新增 `Scope`、`Gaps`、`Evidence` 三张工作表（`Processes` 之后） |
| HTML | 新增 `Coverage scope`、`Trace gaps`、`Link evidence` 三节（`Trace links` 之后） |
| DOCX | 同三张表 |
| PDF | 同三张表 |
| 元数据 | 新增 `Coverage scope`、`Recompute`（含工具版本与复算说明）两行 |

`Recompute` 文案：`PolyPane <version>; every link cites file:line, so the same Markdown snapshot reproduces these pages.` 版本取自 Core 程序集 `AssemblyInformationalVersion`（构建附加的 `+commit` 已裁掉），因此 `PolyPane.Core.csproj` 与 App/Server 同步维护 `Version`。

## 3. 约束

- 证据页只读，不改变任何判定。
- 缺口页与矩阵同源；改变缺口规则时两处一起变。
- 未纳入规则的过程不产生缺口行，只在 `Scope` 页出现。

## 4. 验收

- `dotnet test`：440 + 1 全绿，新增用例断言三张表/三节存在、`of 21 processes` 声明、`HWE.1` 出现在范围页、证据页含 `.md:` 源位置、每个矩阵缺口 ID 出现在 `Gaps` 工作表。
- 真实项目导出：范围页 21 行，缺口页行数与矩阵缺口格数一致。

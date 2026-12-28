# 需求知识图谱：按过程泳道的条目与受控文档视图

- 版本：v2.30.0（目标）
- 前置：v2.22.x 的追溯图与过程评估、v2.27.x 的受控文档、v2.29.x 的知识库视图
- 关联：[路线图](../../ROADMAP.md)、[知识库视图](2026-12-28-wiki-knowledge-base.md)

## 1. 目标

把「条目 + 受控文档」放在同一张按 ASPICE 过程泳道分层的图上，回答两个此前只能靠表格逐行比对的问题：

- 这条需求的下游、验证和证据分别挂上了谁；哪一段是空的。
- 这份受控文档到底覆盖了哪些条目，哪些条目一条证据都没有。

图只画扫描结果里已经存在的事实，不引入新的关系语义，不产生新的判断结论。

## 2. 非目标

- 不生成合规分数、通过率、成熟度等级或「是否可以交付」的结论；图上的数字全是计数。
- 不做力导向自由布局、不做自动聚类、不做跨项目对比。
- 不新增 `[[...]]` 语法或新的关系类型：边只来自既有五类关系与文档 `links`。
- 不落盘图索引、不缓存布局结果；每次按当前扫描结果与过滤条件重算。
- 不把知识页（`kind = wiki`）当作证据：它进图只作为受控文档节点，不消除「无证据」缺口。
- 不改变 `Links` 视图、基线、证据包与导出既有行为。

## 3. 数据模型

### 3.1 节点

| 类型 | 来源 | 标识 | 说明 |
| --- | --- | --- | --- |
| `Item` | `TraceGraph.Nodes` | 条目 id | 与条目区、矩阵、Links 视图同一个节点集合 |
| `Document` | `SupDocument` | `doc:<文档 id>` | 受控文档，含需求文档与知识页；内部键加前缀避免与条目 id 冲突 |

节点字段：`Key`（图内唯一键）、`Id`（原始 id，用于选中联动）、`Label`、`Type`、`ItemKind`、`Process`（泳道）、`Lane`、`X`/`Y`、`Gaps`、`StatusText`、`Degree`。

### 3.2 边

- 条目之间的边：`TraceGraph.Relations`，保留 `TraceRelationKind` 与 `TraceLinkStatus`。
- 文档到条目的边：`SupDocument.Links` 中能解析到条目的每一条，`IsDocumentLink = true`。
- 只有两端都可见的边才画；断链（指向不存在 id）不画线，仍由既有 `UnknownDocumentLink` 诊断报告。

### 3.3 缺口

缺口是逐节点的事实标记，按既有规则结果派生，不新增诊断码：

| 标记 | 判定 | 来源 |
| --- | --- | --- |
| `NoDownstream` | 该条目有 `MissingRefinement` / `MissingImplementation` / `MissingAllocation` / `MissingUpstreamTrace` 之一 | `TraceGraph.Diagnostics` |
| `NoVerification` | 该条目有 `MissingVerification` | 同上 |
| `Isolated` | 该条目有 `IsolatedNode` | 同上 |
| `NoEvidence` | 项目里存在受控文档，但没有一份 `Approved`/`Released` 文档 `links` 到它 | 文档集合 |
| `UnapprovedDocument` | 文档状态不是 `Approved`/`Released` | 文档状态 |
| `UnlinkedDocument` | 文档 `links` 为空，或全部解析失败 | 文档集合 |

`NoEvidence` 只在项目至少有一份受控文档时计算：一个还没有任何文档的项目，不应把每条需求都标成缺证据；这种情况由摘要里的 `documents 0` 表达。

知识页（`kind = wiki`）不参与证据判定，即它 `links` 到条目时也不消除 `NoEvidence`。

## 4. 布局

- 泳道 = ASPICE 过程：顺序固定为 `SYS.1..SYS.5`、`SWE.1..SWE.6`、`HWE.1..HWE.4`，然后是 `Unassigned`，最后一行为 `CONTROLLED DOCUMENTS`。
- 条目落在其主过程（`TraceProcessRules.EffectiveProcesses` 的第一个）的泳道；文档统一放在最后一行。
- 只渲染有内容的泳道；空过程不出空行，避免 15 条空泳道吃掉高度。
- 泳道内节点按 `ItemKind` 再按 id 排序，从左到右排列；一行放不下时在泳道内换行，泳道高度随行数增长，节点不重叠。
- 纯函数：给定图、文档、宽度与过滤条件即得到全部坐标，不读 UI 状态，可单测。
- 画布宽度取面板宽度（下限 560），高度由泳道行数决定；视图内用滚动查看溢出，不缩放到看不清。

## 5. 过滤

| 过滤项 | 默认 | 行为 |
| --- | --- | --- |
| 关系类型 | 全选 | 只保留选中 `TraceRelationKind` 的边 |
| 链接状态 | 全选 | 只保留选中 `TraceLinkStatus` 的边（suspect / retracted 与 Links 视图一致） |
| 显示受控文档 | 开 | 关闭后不画文档节点与文档边 |
| 聚焦缺口 | 关 | 只留缺口节点及其一跳邻居，其余隐藏；摘要给出隐藏数量 |

过滤只影响显示，不重新判定缺口：缺口在完整图上计算，再用于着色。

## 6. 视图与联动

- 位置：过程评估视图切换条新增 `Graph`，与 `V model`、`Links` 等并列；右侧文档面板保持 `Docs | Knowledge` 不变。
- 图上方一行工具条：`Documents` / `Gaps` 开关、关系与状态 chip、`items · documents · gaps · links` 计数、`Export CSV`。
- 缺口节点用警示色边框，普通节点用中性色；文档节点用虚线边框以便与条目区分。
- 点击条目节点：选中该条目并切到它的主过程（与 Links 视图一致），条目区、文档面板跟随。
- 点击文档节点：选中该文档，文档面板滚动到它；不驱动条目区。
- 当前选中条目在图中高亮，不改变磁盘内容、不写索引。
- 空态分两种：未扫描（`Scan a folder to map the trace graph.`）与过滤后为空（`No node matches the current filters.`）。

## 7. 导出

- `Export CSV` 把当前显示的图导出到 `<root>/exports/graph-<timestamp>.csv`，只读扫描结果，不写 Markdown。
- 表头重复计数（`items`/`documents`/`gaps`/`links`），列：`Lane,Type,Id,Title,Status,Gaps`。
- 写入审计日志 `graph.export`，记录导出目录、基线 id 与计数；失败（IO 权限）只更新提示文案。

## 8. 审计与降级

- 只新增一个审计动作 `graph.export`；打开视图、切换过滤、点击节点都不写审计。
- 没有受控文档时不画文档泳道，条目图仍可用；没有条目时整图空态。
- 图的计算是只读的：不改图、不改文档、不改基线；扫描结果变化后由既有刷新流程重建。

## 9. 性能

- 布局是线性扫描 + 按泳道分组，节点数在数百量级时不引入额外阈值；不做力导向迭代。
- 边数量不截断：少画一条边就是少一个事实，宁可慢也不静默丢数据。

## 10. 验收标准

1. 扫描一个含 `SYS.1 → SYS.2 → SWE.1 → SWE.3 → SWE.4` 链路的项目，图上泳道顺序为 `SYS.1`、`SYS.2`、`SWE.1`、`SWE.3`、`SWE.4`，边数与 `TraceGraph.Relations` 一致。
2. 加入一份 `Approved` 且 `links: [SYS-001]` 的文档后，`SYS-001` 的 `NoEvidence` 消失；同一文档改成 `Draft` 后该标记回来，且文档节点出现 `UnapprovedDocument`。
3. 加入一份 `kind = wiki` 且 `links: [SYS-001]` 的文档，`SYS-001` 的 `NoEvidence` 不变。
4. 一份 `links: []` 的文档显示 `UnlinkedDocument`，且不产生任何文档边。
5. 断链文档（`links` 指向不存在 id）不画边，既有 `UnknownDocumentLink` 诊断仍在诊断列表里。
6. 关闭 `Documents` 后文档节点与文档边消失，条目节点坐标不变。
7. 打开 `Gaps` 后只剩缺口节点及其一跳邻居，且被隐藏的数量等于总数减可见数，页面显示该数字。
8. 关闭 `verified_by` 关系后，对应边消失，`MissingVerification` 缺口标记不因此改变。
9. 点击条目节点后条目区选中同一 id；点击文档节点后文档面板选中同一文档，条目区不变。
10. `Export CSV` 生成的文件行数 = 可见节点数 + 2（表头两行），缺口列与界面标记一致。
11. 未扫描项目显示空态文案，不抛异常；空图导出的 CSV 只有表头。

## 11. 测试计划

- Core：泳道顺序与空泳道剔除、节点换行不重叠、`NoEvidence` 只在有文档时生效、知识页不计证据、文档状态缺口、断链不画边、过滤（关系 / 状态 / 文档 / 聚焦缺口）与计数、CSV 表头与行数、空图。
- App：`Graph` 模式切换、点击条目/文档的联动、过滤开关重建、导出写入路径与审计、空态可见性。
- UI 门槛：按既有约定出单文件 HTML demo + Chromium 截图，随提交说明交付，在本机无法真实渲染的环境里作为视觉证据。

## 12. 风险

| 风险 | 处理 |
| --- | --- |
| 图被当成合规结论 | 摘要只给计数与「缺口」字样，不出现分数、百分比和通过/不通过 |
| 文档泳道与条目泳道视觉割裂 | 文档边用独立线型，摘要里同时给条目与文档数量 |
| 大项目画布过高难浏览 | 只渲染有内容的泳道 + 视图内滚动，不缩放文字 |
| 过滤被误读为「问题消失了」 | 缺口在完整图上判定；摘要显示被隐藏的数量 |
| 与 Links 视图职责重叠 | Links 只画条目关系；Graph 额外承载文档与缺口着色，两者过滤 chip 共用同一状态 |

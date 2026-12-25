# 导入差异清单：让“改 Excel”成为可核对的路径

- 版本：v2.13.0
- 关联：[使用友好度评估](../assessments/2026-12-25-usage-friendliness.md) 改进项 3

## 1. 问题

导入是单向只读的，导出的副本被人工修改后重新导入，只能看到一条 `EXPORT COPY` 提示和一个新的条目数——改了什么、漏了什么、关系动了哪条，全凭人工对照。这让“在表格上改两笔再回灌”在实际流程里不可用。

## 2. 设计

新增 `TraceImportDiffer.Compare(TraceImportResult, TraceGraph)`，导入预览时把文件与当前图做一次结构化比对，结果作为差异清单进入界面；写盘行为不变（导入仍然只读源文件，Markdown 仍是唯一真源）。

### 2.1 比对范围

- **只比对文件覆盖的种类**：文件里出现的 `Kind` 集合决定范围，SWE 页缺失不会把全部 SWE 条目报成“缺失”。
- **条目**：新增（图里没有）、标题变化（文件标题非空且不同）、种类变化。
- **关系**：只在“该种类有任一条目带关系”时比对，避免 Word 导入或无关系列的表格把已有关系全报成删除；比较键为 `(关系, 目标)`。

### 2.2 变更码

| 码 | 界面标签 | 含义 |
| --- | --- | --- |
| `Added` | DIFF NEW | 文件里有、图里没有 |
| `Changed` | DIFF CHANGE | 标题或种类不同 |
| `Missing` | DIFF MISSING | 图里有、文件里没有（限覆盖种类） |
| `LinkAdded` | DIFF LINK + | 文件新增的关系 |
| `LinkRemoved` | DIFF LINK − | 文件缺少的关系 |

### 2.3 落点

- `TraceImportItem` 增加 `Links`，Excel 导入在 `Build()` 时把已解析的关系挂到条目上；Word 导入保持为空。
- 导入面板 `ImportSummary` 追加一行摘要：`3 new · 1 changed · 2 missing · 4 links added · 2 links removed`；无差异时为 `no differences against the current graph`。
- 差异前 20 条进入 REVIEW NOTES 列表（`DIFF *` 标签），与既有校对项并列；这些条目只存在于界面，不写入旁写清单文件。
- 图尚未建立时不做比对，摘要保持原来的 `the source file is only read`。

## 3. 边界

- 差异只提示，不自动改 Markdown；回灌仍需人工把改动写进声明（或先导出模板、再按差异逐条修改）。
- 比对不含 `owner`/`status`/`verification` 等属性，只覆盖标识、标题、种类与关系。
- 关系方向以 `From` 为准；跨文件的关系只在 `From` 所在条目下比对。

## 4. 验收

- 单元测试：覆盖种类限定、缺失项、新增项、标题与种类变化、关系增删、无关系文件不报删除、空导入不报任何差异。
- 全量 `dotnet test`：459 全绿；`dotnet build`：0 警告。

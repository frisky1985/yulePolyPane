# 导入补丁：把差异写成可确认的 Markdown 变更

- 版本：v2.14.0
- 关联：[使用友好度评估](../assessments/2026-12-25-usage-friendliness.md)、[导入差异清单](2026-12-25-import-diff.md)

## 1. 问题

v2.13.0 能列出“文件相对当前图改了什么”，但改完仍要人工逐条抄进声明：新增条目要手写块，标题/关系变化要找到原块再改。差异清单因此只完成了“看见”，没完成“回灌”。

## 2. 设计

新增 `TraceImportPatcher`，把 `TraceImportDiffer` 的结果转成补丁计划并应用；源工作簿仍然只读，写的是 Markdown。

### 2.1 计划（Plan）

`Plan(import, graph, projectRoot, appendRelativePath)`：

| 差异 | 计划动作 |
| --- | --- |
| `Added` | `Append`：用 `TraceImportDeclaration.Render` 生成声明块，写入目标 Markdown（默认 `imports/<文件名>.md`，不存在则创建） |
| `Changed` / `LinkAdded` / `LinkRemoved` | `Rewrite`：定位该条目所在文件的 `polypane` 块，就地改写 |
| `Missing` | 不进入计划（不删除任何声明） |
| 找不到源文件 | `Skip`，附原因 |

计划暴露 `Appended` / `Rewritten` / `Skipped` / `Notes`，界面据此决定按钮可用性。

### 2.2 应用（Apply）

- **只改必要字段**：`title`（文件标题非空时）、`kind`、`links`（仅当该种类在文件里带关系列）；`processes`、`attributes`（owner/status）、其余自定义键原样保留。
- **块内改写**：与 `TraceLinkEditor` 一致，只替换围栏内内容，保留缩进、围栏位置与文件其余字节；换行符跟随原文件（CRLF/LF）。
- **中文不转义**：序列化使用 `UnsafeRelaxedJsonEscaping`，中文标题与责任人保持可读。
- **原子写**：临时文件 + `File.Move`；`imports/` 不存在时创建。
- 块找不到（文件被改过）→ `Skip` 并报告，不抛异常。

### 2.3 界面

IMPORT 面板新增 `Apply changes`：仅当差异非空时可用；应用后重新扫描、写 `trace.import.apply` 审计（目标为源文件名、明细为计数），状态栏显示 `Applied import to N file(s): X appended · Y rewritten · Z skipped`。

## 3. 边界

- 不删除条目：图里有、文件里没有的只提示。
- 不合并冲突：块缺失即跳过，需要人工确认。
- 不会把导入文件的属性（owner/status）写回：v2.14.0 时 Excel 的属性列不进模型。v2.15.0 起由 [属性列导入](2026-12-25-attribute-columns.md) 补齐。
- 追加的声明使用模板默认 `processes`（按种类取默认过程）与 `status: draft`，需要时手动补。

## 4. 验收

- 单测：追加新条目 + 就地改写标题与关系（保留 owner/attributes）；缺失项不动原文；块消失时报 `Skip` 且 `Changed=false`；应用后再次 `Plan` 为空（幂等）。
- 全量 `dotnet test`：463 全绿；`dotnet build`：0 警告。

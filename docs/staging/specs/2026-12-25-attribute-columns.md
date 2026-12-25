# 属性列导入：负责人与状态的往返

- 版本：v2.15.0
- 关联：[导入补丁](2026-12-25-import-patch-apply.md)、[使用友好度评估](../assessments/2026-12-25-usage-friendliness.md)

## 1. 问题

v2.14.0 的补丁只回写 `title`/`kind`/`links`，改写时保留 `attributes` 原值。原因是 `TraceImportItem` 不携带负责人与状态：Excel 的“负责人 / 状态”列只在生成 Markdown 文本时用过一次，之后就在内存模型里丢失。于是“在表格里换个责任人、把状态改成已接受”这类最常见的评审动作无法回灌。

## 2. 设计

### 2.1 条目携带属性

`TraceImportItem` 增加 `Owner`、`Status`（空串表示来源没有该列）。Excel 导入在创建条目时就解析两列，`DraftItem` 复用同一份值渲染声明，避免“渲染一次、模型里没有”。

### 2.2 状态词归一

真实模板写“接受 / 开发 / 待评审 / 作废”，不是 `approved / draft / in_review / obsolete`。`ResolveStatus` 增加别名表，先按规范值精确匹配，再按 `TraceExcelLayout.Normalize`（小写、去非字母数字、保留中文）查别名：

| 模板常见值 | 规范值 |
| --- | --- |
| 草稿、新建、待定、开发、开发中、进行中、wip、in progress | `draft` |
| 评审、评审中、审核中、待评审、review、under review | `in_review` |
| 接受、已接受、批准、已批准、通过、发布、已发布、accepted、released | `approved` |
| 拒绝、驳回、不通过、rejected | `rejected` |
| 废弃、作废、失效、deprecated | `obsolete` |

仍不认识的词保留 `UnknownStatus` 提示，条目状态留空（渲染时按 `draft` 处理）。

### 2.3 差异与补丁

- `TraceImportDiffer`：条目带非空 `Owner`/`Status` 时，与图中 `attributes` 比较，不同则产出 `Changed`（`owner '张伟' → '李娜'`、`status 'approved' → 'in_review'`）。没有该列的文件不会误报属性变化。
- `TraceImportPatcher`：改写声明时，`attributes.owner` / `attributes.status` 按条目值更新；`attributes` 缺失则创建，其他属性（`verification`、`result`、`executedAt` 等）原样保留。追加的新声明本就带这两项。

## 3. 边界

- 只处理 `owner` 与 `status`；`verification`/`result` 等状态类列仍不导入。
- 状态归一只认上表；域外词汇仍报 `UnknownStatus`，不做模糊猜测。
- 责任人列若为空，不覆盖图中已有的 owner。

## 4. 验收

- Excel：双语表头下 `负责人 Owner` / `状态 Status` 进入 `Items[].Owner/Status`；`接受`→`approved`、`开发`→`draft`、`待评审`→`in_review`、`??`→空 + 提示；生成的 Markdown 声明带同样属性。
- 差异：owner/status 变化各产一条 `Changed`；无属性列的文件零变化。
- 补丁：改写后 `attributes.owner/status` 生效，其余属性保留。
- 全量 `dotnet test`：466 全绿；`dotnet build`：0 警告。

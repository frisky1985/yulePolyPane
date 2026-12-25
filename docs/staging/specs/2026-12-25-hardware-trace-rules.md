# HWE 追溯规则：硬件过程进入判定

- 版本：v2.17.0
- 关联：[使用友好度评估](../assessments/2026-12-25-usage-friendliness.md)

## 1. 问题

`Scope` 页一直写着“HWE.1-4 未纳入”，因为工具没有硬件工作产品类型，`HWE.x` 也不是合法过程。结果是：硬件团队把需求/架构/详设/验证写进 Markdown 后，只能看表格，拿不到缺口判定与证据页。

## 2. 设计

### 2.1 新工作产品类型

`TraceNodeKind` 末尾追加（保持既有枚举数值不变）：

| 类型 | 默认过程 |
| --- | --- |
| `HardwareRequirement` | HWE.1 |
| `HardwareArchitecture` | HWE.2 |
| `HardwareDetailedDesign` | HWE.3 |
| `HardwareQualificationTest` | HWE.4 |

`TraceProcessValues.All` 增加 `HWE.1`–`HWE.4`；`kind` 别名加入 `hwe1`–`hwe4`；Excel 工作表名提示加入“硬件需求 / 硬件架构 / 硬件详设 / 硬件详细设计 / 硬件验证 / 硬件合格性”，并放在“详细设计”之前，避免“硬件详细设计清单”被当成软件详设。

### 2.2 规则

| 过程 | 出向要求 | 入向要求 |
| --- | --- | --- |
| HWE.1 | `implements` → HWE.2/HWE.3；`allocated_to` → HWE.2；`verified_by` → HWE.4 | `allocated_to` ← SYS.2；`refines` ← SYS.1 |
| HWE.2 | `implements` → HWE.3；`verified_by` → HWE.4 | `implements` ← HWE.1；`allocated_to` ← HWE.1/SYS.2 |
| HWE.3 | — | `implements` ← HWE.1/HWE.2 |
| HWE.4 | — | `verified_by` ← HWE.1/HWE.2 |

SYS.2 与 SYS.3 的 `allocated_to` 目标增加 `HardwareArchitecture`，使系统层能直接分配到硬件架构。

导入时下游列的关系推断同步扩展：`SYS.2→HWE.2`、`HWE.1→SYS.2`（allocated_to）、`HWE.1/HWE.2→HWE.3`（implements）；测试列仍按“目标是测试类 → verified_by”。

### 2.3 相关的判定与视图

- `TraceExcelLayout.IsTestKind`、`TraceTestCoverage`、`TraceChain`、`GitLabTraceImporter` 把 `HardwareQualificationTest` 计入测试类，硬件详设/架构计入设计类。
- `VModelLinkLayout.LayerOf` 为 HWE.1-4 指定 2/3/4/5 层，硬件条目出现在链路图。
- `TraceReviewEvidence.ScopeStatement` 改为按已知过程动态生成：现在是“15 of 21”，未覆盖的 MAN/SUP 明确为“process-level，无条目追溯规则”。
- **整备度口径**：`TraceAssurance` 的总状态只统计有工作产品（`NodeCount > 0`）的过程——纯软件项目不会因为 HWE 为空而变成“进行中”，硬件项目一旦有条目就参与判定。

## 3. 有意保留

- V 形站点图仍是 SYS/SWE 形状：硬件条目通过链路图、矩阵列与证据页呈现，不额外造站点，避免把“详细设计”画到验证臂上。
- MAN.3/MAN.5/SUP.x 是过程级，不对应工作产品，只出现在 `Scope` 页并明确“无条目追溯规则”。

## 4. 验收

- 规则矩阵：16 条规则、过程列表与 `TraceProcessValues.All` 完全一致；`DefaultProcessFor` 覆盖 16 类。
- 硬件链（SYS.2 → HWE.1 → HWE.2 → HWE.3，HWE.1/HWE.2 → HWE.4）在 HWE.1-4 四个过程均判 `Ready`。
- Excel：四个“硬件…清单”页分别映射到四种硬件类型。
- 纯软件演示项目总状态仍为 `Ready`，`ActiveProcesses` 为 11。
- 全量 `dotnet test`：470 全绿；`dotnet build`：0 警告。

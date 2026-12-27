# ASPICE 3.1 过程证据目录与基线复算（P0）

- 版本：v2.24.0
- 关联：[ASPICE 合规流程与文档管理路线图](../../.trae/documents/aspice31-compliance-document-roadmap-2026-12-27.md) §4.1

## 1. 问题

现有追溯只覆盖 15 个工程过程（SYS.1–5、SWE.1–6、HWE.1–4）的关系规则，管理/支持过程只在导出的覆盖范围里列条目和缺口，没有“这条业务记录在哪里、谁负责、是否批准、修订号是什么”的登记位。基线也只冻结图与文档，不冻结当时的规则裁剪、证据目录版本和策略原文，审核者无法精确重放当时的判定配置。

本阶段不引入合规评分、通过率或成熟度等级，只登记事实并给出 `Available / Needs review / Missing / Not applicable` 四种状态。

## 2. 证据目录（22 个过程）

新增 `Aspice31EvidenceCatalog`：

- `Standard = "ASPICE 3.1"`，`CatalogVersion = "aspice31-evidence-2"`（P0 为 `-1`，P1 增加 GP 2.1/2.2 逐条目录后升级；slot 集合未变）。
- 22 个过程 = 现有 15 个工程过程 + MAN.3、MAN.5、SUP.1、SUP.7、SUP.8、SUP.9、SUP.10。
- 每个过程有 `Area`、`Purpose`、`Slots`，以及 12 条 GP 2.1.1–2.1.6 / 2.2.1–2.2.6 通用实践。工程过程的证据来自追溯图本身，P0 不设记录槽；管理/支持过程声明最小证据槽。
- 每个 slot：稳定 `SlotId`、`Title`、`Required`、`OwnerRole`、`EvidenceType`、`GpGroups`（GP 2.1 / GP 2.2）、`EvidenceDimensions`、`Sources`、`ApprovalRequirement`。
- `TraceProcessValues.All` **保持 15 项不变**；MAN/SUP 不进入工程节点矩阵。

首批证据槽：

| 过程 | Slot |
| --- | --- |
| MAN.3 | 项目计划、职责与资源、项目状态/监控 |
| MAN.5 | 风险登记、风险评估与处置、风险复核 |
| SUP.1 | 质量保证计划、QA 评审、非符合项与升级 |
| SUP.7 | 受控文档、版本/owner/批准、发布与停用 |
| SUP.8 | 配置项清单、基线、变更控制、配置审计 |
| SUP.9 | 问题登记、根因与行动、关闭验证 |
| SUP.10 | 变更请求、影响分析、批准、实现与关闭 |

GP 映射只到 GP 2.1 / GP 2.2 组及证据维度，不伪造未经组织评估员复核的逐条 GP 编号；逐条映射留给 P1。

## 3. `polypane-doc` 扩展

`SupDocument` 新增可选字段，旧文档缺省行为不变：

- `processes: string[]`：允许声明 MAN/SUP 及工程过程；只用于证据归类，不进入工程节点矩阵。缺省为 `["SUP.7"]`。
- `evidenceType: string`：与 slot 的 `EvidenceType` 匹配。
- `notApplicable: bool`：显式豁免。
- `rationale: string`：豁免理由。
- `externalRef: string`：外部证据指针，存在即视为“未由 PolyPane 核验”。

未知 `process` 产生 `UnknownDocumentProcess` 警告且不参与归类；未知 `evidenceType` 产生 `UnknownDocumentEvidenceType` 警告；`notApplicable` 缺 `owner` 或 `rationale` 产生 `IncompleteNotApplicableDocument` 警告。ID、Revision、Source、Version、Status、Links 的语义与序列化保持兼容。

## 4. 过程证据评估

新增 `TraceProcessEvidence`：

- `Available`：存在匹配记录、类型匹配、`Approved/Released`、`owner` 非空、没有未核验的 `externalRef`。
- `Needs review`：记录存在但 `Draft/InReview`、缺批准人、`externalRef` 非空，或豁免字段不全。
- `Missing`：Required slot 没有匹配记录。
- `Not applicable`：匹配记录显式 `notApplicable`、已批准、`owner` 与 `rationale` 非空；始终单独展示，不计作 Available。

输出行包含 Process、Slot、GP group、Required、State、Owner、Source、Revision、Approval、Rationale、Reason，供四格式导出和 UI 共用。

## 5. 策略 `.polypane/trace/evidence-policy.json`

```json
{
  "mode": "warn",
  "catalogVersion": "aspice31-evidence-2",
  "slots": {
    "MAN.5-REVIEW": { "required": false }
  }
}
```

- 默认 `warn`：缺证据只提示，不阻断冻结；旧项目无需迁移。
- `block`：只把 Required 的 `Missing / Needs review` 加入冻结阻断；`Not applicable` 仍必须被审核者看到。
- 未知模式、未知 slot、非法 JSON 拒绝加载并返回诊断；目录版本不匹配时保留策略但提示。

## 6. 基线执行上下文与复算

`TraceBaseline.ExecutionContext`（可选）：

- `ToolVersion`、`TemplateId`、`EvidenceCatalogVersion`。
- `RuleConfigurationJson` 及 SHA-256。
- `EvidencePolicyJson` 及 SHA-256。

冻结时同时保存过程证据结果 `ProcessEvidence`。`ComputeContentHash` 在有执行上下文时纳入上下文与证据行；没有上下文的旧基线仍走原验证分支，`GraphDigest` 与 `ComputeSourceDigest` 含义不变。

新增复算校验 `TraceBaselineRecompute.Verify`：

- 用基线内保存的图重算过程评估，与保存结果逐过程比较。
- 用基线内保存的策略原文重算证据，与保存证据逐 slot 比较；读取当前工作区策略不影响复算结果。
- 报告具体不一致项；不改写基线。

## 7. 导出与界面

- `TraceReviewEvidence` 的覆盖范围改为目录驱动，声明 22 个过程并显式包含 SUP.7。
- HTML/DOCX/XLSX/PDF 新增 `Process evidence` 与 `Evidence gaps` 页/工作表；既有 `Evidence` 页继续表示关系声明证据，不改名。
- manifest 增加目录版本、执行上下文哈希与过程证据哈希；不增加合规分数。
- `PROCESS ASSURANCE` 增加 `Evidence` 模式：Area/State 过滤、来源定位、事实计数与首个需处理缺口；V-model 的 11 站点、5 对关系、Fold/zoom 行为不变。

## 8. 验收

1. 目录：22 过程、SlotId 唯一、15 工程规则不变、SUP.7 显式覆盖。
2. 兼容：旧 `polypane-doc` 解析与修订不变；新增字段与未知值有明确诊断。
3. 状态：四种状态定义成立；缺 rationale/owner 的豁免不成立。
4. 门禁：默认 warn 不阻断；block 只阻断 Required 缺口；既有图 Error 与未批准文档行为不回归。
5. 基线：旧基线继续 Verify；上下文篡改被发现；冻结配置复算一致，当前配置变化不影响复算。
6. 导出：四格式过程证据行一致，manifest 哈希与目录版本正确，无合规分数。
7. UI：过滤、来源定位、默认警告、严格阻断与 V-model 既有测试全部通过。

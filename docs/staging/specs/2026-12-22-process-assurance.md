# PolyPane 过程保证技术规格（M2）

milestone: M2（见 docs/ROADMAP.md）
status: M2 已实现（见 docs/ROADMAP.md）
date: 2026-12-22
based_on: docs/staging/specs/2026-12-21-aspice-traceability.md

## Decisions

product_boundary: M2 在 M1 的身份、关系与版本语义之上，完整执行 SYS.1–5 与 SWE.1–6 的必备关系规则，并交付不可变基线、相对基线的影响确认和评估证据包。不引入合规分数、电子签名、审批流或服务端存储。

rule_matrix: 每个过程按其工作产品类型（节点类型）定义一组必备出边和一组必备入边。出边要求“必须存在一条指向允许目标类型的指定关系”；入边以选项列表表达，任一选项满足即可。规则按节点生效，不按文件或目录生效。

effective_process: 节点的有效过程集合 = 节点声明的 `processes` ∪ 该节点类型的默认过程。默认过程为：StakeholderRequirement→SYS.1、SystemRequirement→SYS.2、SystemArchitecture→SYS.3、SystemIntegrationTest→SYS.4、SystemQualificationTest→SYS.5、SoftwareRequirement→SWE.1、SoftwareArchitecture→SWE.2、SoftwareDetailedDesign→SWE.3、CodeUnit→SWE.3、UnitTest→SWE.4、SoftwareIntegrationTest→SWE.5、SoftwareQualificationTest→SWE.6；Problem、ChangeRequest、Evidence 无默认过程。声明与类型不匹配的过程只产生 Info 诊断，不改变节点身份。

relation_satisfaction: 只有 `Active` 与 `Suspect` 关系满足规则；`Retracted` 关系不满足任何必备关系。规则结果区分“真实缺口”（缺关系）与“数据不完整”（断链、重复、无法解析），并统一以诊断表达。

assessment_status: 过程状态由规则结果派生，取值 `NotStarted`、`InProgress`、`Ready`、`Blocked`，不产生数值评分。`NotStarted` 表示该过程没有映射到任何节点；`Blocked` 表示该过程存在 Error 诊断；`InProgress` 表示无 Error 但存在 Warning（缺口或 Suspect 关系）；`Ready` 表示无 Error 且无 Warning。Suspect 关系单独计为 suspect 并使过程进入 `InProgress`，但不计入 gap 数。项目总体状态取最差：任一 Error 或 Blocked→`Blocked`；否则存在 InProgress 或仍有过程 NotStarted→`InProgress`；全部 Ready→`Ready`；全部 NotStarted→`NotStarted`。

baseline_contract: 基线是冻结时刻的不可变证据，包含节点、关系、过程评估、源版本、前一条基线标识与前一条基线内容哈希。冻结前必须没有任何 Error 诊断；冻结失败返回阻断诊断且不写入文件。基线一旦写入不得覆盖或修改；相同内容重复冻结按幂等处理。

hash_chain: 基线包含 `GraphDigest`（节点、关系、过程评估与源版本的规范化 SHA-256）和 `ContentHash`（基线元数据与前一条哈希的规范化 SHA-256）。校验时重新计算两者并要求与存储值一致；链校验要求每条基线的 `PreviousHash` 等于前一条基线的 `ContentHash`，首条为空。

impact_contract: 影响分析以最近冻结基线为参照，按稳定业务编码比较节点与关系。节点版本变化记为 Changed，新增记为 Added，消失记为 Removed。Changed/Added 节点在当前图中的传递下游闭包构成受影响集合，路径保留可解释的逐跳关系；闭包内经过 Suspect 关系的路径单独标记。相对基线新增或消失的关系同样列入报告。

evidence_contract: 证据包是一次评估的不可变目录，包含 `snapshot.json`、`assessment.json` 与 `manifest.json`，并写出 `manifest.sha256`。清单记录每个文件的 SHA-256 与字节长度、源版本、基线标识与哈希、总体状态。写入使用临时目录后原子改名，已存在时追加序号而不覆盖；校验时重新计算清单与文件哈希。

ui_contract: Trace Explorer 在摘要下增加 Assurance 面板，按 SYS.1–5、SWE.1–6 顺序显示过程状态、节点数、缺口数与错误数；右侧显示基线卡片（当前基线、哈希、最近冻结结果）与影响列表。提供 `Freeze baseline` 与 `Impact since baseline` 操作；存在 Error 时冻结被禁用并显示原因；影响项可点击定位到节点。

no_score: 任何界面与导出都只显示状态、计数与诊断，不显示百分比、等级或“合规分数”。

failure_modes: 无节点时所有过程为 NotStarted；无基线时影响操作提示先冻结；基线损坏或哈希不符时报告校验失败而不自动修复；证据包路径已存在时追加序号；写入使用临时文件/目录替换。

storage: 基线位于 `.polypane/trace/baselines/`，证据包位于 `.polypane/trace/evidence/`。两者均为可重建派生物的封存记录，不修改 `snapshot-*.json` 的既有内容。

## M2 contracts

rule_matrix_table:

| 过程 | 节点类型 | 必备出边 | 必备入边（任一） |
| --- | --- | --- | --- |
| SYS.1 | StakeholderRequirement | refines → SystemRequirement | — |
| SYS.2 | SystemRequirement | allocated_to → SystemArchitecture/SoftwareArchitecture；verified_by → SystemQualificationTest/SystemIntegrationTest | refines ← StakeholderRequirement |
| SYS.3 | SystemArchitecture | allocated_to → SystemArchitecture/SoftwareArchitecture；verified_by → SystemIntegrationTest | allocated_to ← SystemRequirement |
| SYS.4 | SystemIntegrationTest | — | verified_by ← SystemArchitecture |
| SYS.5 | SystemQualificationTest | — | verified_by ← SystemRequirement |
| SWE.1 | SoftwareRequirement | implements → SoftwareArchitecture/SoftwareDetailedDesign/CodeUnit；verified_by → SoftwareQualificationTest/SoftwareIntegrationTest | allocated_to ← SystemRequirement；allocated_to ← SystemArchitecture；refines ← SystemRequirement |
| SWE.2 | SoftwareArchitecture | implements → SoftwareDetailedDesign/CodeUnit；verified_by → SoftwareIntegrationTest | implements ← SoftwareRequirement；allocated_to ← SystemArchitecture |
| SWE.3 | SoftwareDetailedDesign | implements → CodeUnit | implements ← SoftwareArchitecture |
| SWE.3 | CodeUnit | verified_by → UnitTest | implements ← SoftwareDetailedDesign |
| SWE.4 | UnitTest | — | verified_by ← CodeUnit |
| SWE.5 | SoftwareIntegrationTest | — | verified_by ← SoftwareArchitecture |
| SWE.6 | SoftwareQualificationTest | — | verified_by ← SoftwareRequirement |

finding_codes: 缺口诊断代码按关系类型映射：`refines`→`MissingRefinement`、`allocated_to`→`MissingAllocation`、`implements`→`MissingImplementation`、`verified_by`→`MissingVerification`、`affects`→`MissingImpact`；缺少必备入边统一为 `MissingUpstreamTrace`。`ChangeRequest`/`Problem` 必须以 `affects` 指向受影响项，否则产生 `MissingImpact`。过程声明与类型不匹配产生 `UnexpectedProcessAssignment`（Info）。诊断新增可选 `Process` 字段标识归属过程。

assessment_shape: `TraceAssuranceReport` 暴露 `Processes`、`Status`、`ReadyCount`、`GapCount`、`SuspectCount`、`ErrorCount`；`TraceProcessAssessment` 暴露 `Process`、`Status`、`NodeCount`、`Findings`、`GapCount`、`SuspectCount`、`ErrorCount`、`Reason`。

baseline_shape: `TraceBaseline` 暴露 `BaselineId`、`FrozenAt`、`SourceRevision`、`PreviousBaselineId`、`PreviousHash`、`GraphDigest`、`ContentHash`、`Nodes`、`Relations`、`Processes`。`BaselineId` 形如 `BL-<UTC 时间戳>-<GraphDigest 前 8 位>`。

freeze_api: `TraceBaselineFactory.GetBlockers(graph)` 返回全部 Error 诊断；`TraceBaselineFactory.Create(graph, sourceRevision, previous, frozenAt)` 在存在阻断诊断时抛出 `InvalidOperationException`；`TraceBaselineStore.FreezeAsync(graph, sourceRevision, frozenAt)` 返回 `TraceFreezeResult(Baseline, Blockers, Path)`，阻断时不写入。`TraceBaselineStore.VerifyChainAsync()` 返回 `TraceBaselineChainResult(IsValid, Problems)`。

impact_shape: `TraceImpactReport` 暴露 `BaselineId`、`Changes`、`Impacted`、`SuspectRelations`、`AddedRelations`、`RemovedRelations`、`AffectedCount`。`TraceNodeChange` 暴露 `Kind`、`NodeId`、`NodeKind`、`Before`、`After`；`TraceImpactItem` 暴露 `Node`、`RootId`、`Path`、`SuspectPath`。

evidence_shape: `TraceEvidencePackage` 暴露 `DirectoryPath`、`Manifest`、`ManifestSha256`；`TraceEvidenceManifest` 暴露 `PackageId`、`CreatedAt`、`SourceRevision`、`BaselineId`、`BaselineHash`、`Status`、`Files`。`TraceEvidenceStore.VerifyAsync(directory)` 返回 `TraceEvidenceVerification(IsValid, Problems)`。

component_layout:
- `PolyPane.Core/Traceability/TraceProcessRules.cs`：规则矩阵、默认过程、有效过程、节点规则评估。
- `PolyPane.Core/Traceability/TraceAssurance.cs`：过程评估与总体状态。
- `PolyPane.Core/Traceability/TraceBaseline.cs`：基线模型、规范化哈希、冻结与存储。
- `PolyPane.Core/Traceability/TraceImpact.cs`：相对基线的影响分析。
- `PolyPane.Core/Traceability/TraceEvidencePackage.cs`：证据包生成与校验。
- `PolyPane.App/ViewModels/TraceExplorerViewModel.cs`：评估集合、冻结命令、影响列表。
- `PolyPane.App/Views/TraceExplorerView.axaml`：Assurance 面板与基线操作。
- `PolyPane.Core.Tests/AssuranceTests.cs`：纯领域测试，不依赖网络与 UI。

## Tests

matrix_test: 11 个过程均有至少一条规则；完全连通的 SYS.1→SYS.2→SYS.3→SWE.1→SWE.2→SWE.3→SWE.4 链上的节点全部 Ready，且没有缺口诊断。

missing_relation_test: 缺少 `allocated_to`/`implements`/`verified_by` 的系统与软件需求分别产生对应缺口诊断，且诊断携带所属过程。

incoming_test: 没有上游 `refines`/`allocated_to` 的节点产生 `MissingUpstreamTrace`；补上任意一个允许的上游选项后缺口消失。

status_test: 空图为 NotStarted；仅有节点但缺关系为 InProgress；完整链为 Ready；断链产生 Error 并使相关过程变为 Blocked。

impact_mapping_test: ChangeRequest/Problem 缺少 `affects` 产生 `MissingImpact`。

baseline_freeze_test: 存在 Error 时冻结被拒且不产生文件；无 Error 时冻结成功，`Verify` 返回真，序列化往返一致。

baseline_chain_test: 连续两次冻结形成哈希链，第二条的 `PreviousHash` 等于第一条的 `ContentHash`；篡改任一字段后 `Verify` 返回假且链校验报告问题。

baseline_immutability_test: 对同一基线的文件再次写入不覆盖内容；图变化后既有基线内容与哈希不变。

impact_test: 调整上游需求后，下游闭包包含全部后代并给出路径；关系被标记 Suspect 的路径被标记；新增与删除节点分别记录为 Added/Removed。

evidence_test: 证据包生成 snapshot/assessment/manifest/manifest.sha256 四个文件；清单哈希与文件实际哈希一致；`VerifyAsync` 通过；删除或修改文件后校验失败；再次生成不覆盖既有目录。

ui_test: 打开测试项目后 Assurance 面板显示过程状态；无 Error 时冻结成功并显示基线标识；修改上游后影响列表列出下游节点并可选择。

regression_gate: M1 既有 Core 测试全部通过；App Release 构建 0 警告；Windows x64 单文件重新发布。

## Working notes

confirmed: M1 已实现稳定身份、双向查询、快照与飞书只读导入；M2 复用同一身份与关系模型，不重写节点 ID 语义。

progress: M2 已实现规则矩阵、过程评估、基线哈希链、影响分析与证据包；Trace Explorer 增加 Assurance 面板、冻结与影响列表；Core 测试 58 项通过，Release 构建 0 警告。

open_question: 组织是否要求在 SYS.1 之前纳入需求获取证据（会议纪要、客户输入）；当前以 StakeholderRequirement 节点表达。

open_question: 组织是否要求基线包含测试结果文件哈希；当前证据包只封存图、评估与清单。

ruled_out: 不在 M2 计算合规分数、引入审批签名、写入飞书或上传证据包到服务端。

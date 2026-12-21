# PolyPane Git 锚定基线校验技术规格（M2.x）

milestone: M2 扩展（见 docs/ROADMAP.md）
status: 已实现
date: 2026-12-22
based_on: docs/staging/specs/2026-12-22-process-assurance.md、docs/staging/specs/2026-12-22-sup7-sup8-mvp.md

## Decisions

product_boundary: Git 承担源文件的版本、历史与内容寻址；Polypane 继续承担评估语义与封存证据。本扩展新增“从 Git 重建基线输入并校验”的能力，让基线可以被独立复现，而不是把基线或证据包本身交给 Git 托管。不改变既有基线文件格式，不引入服务端、签名或合规评分。

revision_anchor: 只有 `SourceRevision` 为 40–64 位十六进制 commit SHA 的基线才可从 Git 校验。校验目标可以是 SHA、分支或标签，先经 `git rev-parse --verify <rev>^{commit}` 解析为 commit SHA，再与基线记录的 `SourceRevision` 比较；解析结果不一致直接判为不通过。

source_digest: 新增“源摘要”，只覆盖节点（id/kind/title/processes/revision）、关系（from/to/kind/status）与文档（id/version/status/revision），不覆盖过程评估。规则矩阵演进会改变评估结果，但不应该把“源未变化”误判为篡改；评估差异单独以 `AssessmentDrift` 提示，不影响通过与否。

git_export: 使用 `git archive --format=tar` 把目标 commit 导出到系统临时目录，再用 `System.Formats.Tar` 解包；不创建工作树、不修改仓库状态、不依赖工作区当前内容。导出目录在校验结束后删除，删除失败不影响结论。

fixed_revision_scan: 导出目录没有 `.git`，因此扫描器注入固定 revision provider，返回被校验的 commit SHA。这样重建出的节点修订为 `<commit>:<contentHash>`，与冻结时完全一致；否则会退化为 `sha256:<hash>` 而产生假差异。

difference_report: 源摘要不一致时按稳定身份给出明细：`Removed from Git`、`Added in Git`、`Changed in Git`（节点）、`Removed link`/`Added link`（关系）、`Removed document`/`Added document`/`Changed document`（文档）。明细最多保留 20 条，其余以计数表达。

failure_modes: 基线自身摘要或内容哈希不符、`SourceRevision` 非 SHA、git 不可执行、目标提交无法解析、`git archive` 失败，均返回未通过并给出原因；不修改基线、不自动修复、不回退到工作区扫描。

non_git_products: 飞书 Bitable/云文档等非 Git 来源的工作产品无法从 Git 重建，校验会报告差异。这是预期行为：它说明该基线不是纯 Git 可复现的证据，需要在组织层面决定是否接受。

ui_contract: 基线卡片增加 `Verify from Git`。仅当存在基线且其 `SourceRevision` 为 SHA 时可用；执行结果（通过、差异数、评估漂移提示）写入基线状态文本，不弹窗、不评分。

no_score: 所有输出只包含通过/未通过、差异明细与计数，不显示百分比或合规等级。

storage: 校验过程只读取 `.polypane/trace/baselines/` 中的基线文件与 Git 对象库；不写入基线、不写入证据包。临时导出目录位于系统临时目录。

## Contracts

source_api: `IGitRevisionSource.ResolveCommitAsync(repositoryRoot, revision, cancellationToken)` 返回 commit SHA 或 null；`ExportAsync(repositoryRoot, commit, destinationDirectory, cancellationToken)` 把该 commit 的文件导出到目标目录。默认实现 `GitCliRevisionSource` 调用 `git` 命令行。

verifier_api: `TraceBaselineVerifier.IsGitRevision(string?)` 判断是否为 40–64 位十六进制；`TraceBaselineVerifier.VerifyAsync(projectRoot, baseline, revision?, source?, cancellationToken)` 返回 `TraceGitVerification`。

verification_shape: `TraceGitVerification` 暴露 `IsVerified`、`Revision`（请求的引用）、`Commit`（解析后的 SHA）、`Problems`（阻断原因）、`Differences`（源差异明细）、`AssessmentDrift`（评估是否与基线不同）、`Summary`（单行结果）。

digest_api: `TraceBaselineHasher.ComputeSourceDigest(nodes, relations, documents, sourceRevision)` 返回规范化 SHA-256；`sourceRevision` 统一小写后参与计算。

component_layout:
- `PolyPane.Core/Traceability/GitBaselineVerification.cs`：Git 访问抽象、CLI 实现、校验器与差异报告。
- `PolyPane.Core/Traceability/TraceBaseline.cs`：新增 `ComputeSourceDigest`。
- `PolyPane.App/ViewModels/TraceExplorerViewModel.cs`：`VerifyFromGitCommand` 与基线状态文本。
- `PolyPane.App/Views/TraceExplorerView.axaml`：基线卡片按钮。
- `PolyPane.Core.Tests/GitVerificationTests.cs`：使用伪造的 `IGitRevisionSource`，不依赖网络与真实 Git 仓库。

## Tests

reproduce_test: 以纯 Git 工作区冻结含文档的基线后，伪造导出器还原同一份文件，校验通过，`Problems` 与 `Differences` 为空，`AssessmentDrift` 为假。

working_tree_independence_test: 冻结后修改工作区源文件，但导出器仍提供 commit 快照，校验保持通过，证明结论只依赖 Git 内容。

difference_test: 导出器提供被修改的 commit 快照时，校验不通过，差异包含对应节点/关系/文档的 Changed/Added/Removed 明细。

non_git_revision_test: 基线 `SourceRevision` 为 `rev-1` 时校验不通过并说明需要 Git SHA。

tampered_baseline_test: 篡改基线文档状态导致自身哈希不符时，校验在任何 Git 操作前即失败。

missing_document_test: commit 快照缺少文档声明时，差异报告 `Removed document`。

ui_test: 打开 Git 仓库演示项目后 `Verify from Git` 可用；执行后基线状态显示通过或差异数。

regression_gate: 既有 Core 测试全部通过；App Release 构建 0 警告；Windows x64 单文件重新发布。

## Working notes

confirmed: 基线与证据包已记录 `SourceRevision`；既有 `ComputeGraphDigest` 含过程评估，不适合规则演进后的重建比对。

progress: 已实现源摘要、Git CLI 导出、固定修订扫描、差异报告、评估漂移提示与 Trace Explorer 操作；Core 测试 77 项通过，Release 构建 0 警告。

open_question: 是否需要在证据包清单中记录 `RuleVersion`，以便把评估漂移升级为可判定的版本差异。

open_question: 是否接受“非 Git 来源工作产品不可重建”的组织政策；当前只报告差异，不做豁免。

ruled_out: 不在本扩展中实现签名标签验证、Git 托管证据包、服务端审计或自动修复基线。

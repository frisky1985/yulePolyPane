# ASPICE 3.1 文档生命周期与版本差异（P1）

- 版本：v2.25.0
- 关联：[ASPICE 路线图](../../.trae/documents/aspice31-compliance-document-roadmap-2026-12-27.md) §4.2
- 前置：[P0 过程证据目录](2026-12-27-aspice31-process-evidence.md)

## 1. 目标

让 `polypane-doc` 记录从“状态字段”变为可审计的生命周期：

- 只允许 `Draft → In review → Approved → Released → Obsolete`，评审被拒时允许 `In review → Draft`，并允许 `Approved / Released → Obsolete`。
- 记录批准人、批准时间与审批引用；本地模式明确标注“声明的 reviewer”，不伪装认证身份。
- 与冻结基线做逐行版本差异，定位到 `file:line`。
- 从基线记录创建新 Draft，使用新 id、递增版本和 `supersedes`，绝不改写冻结历史。
- 提供 MAN/SUP 记录骨架模板，只在用户显式点击后创建 Draft，不自动生成批准、风险结论或关闭证据。

## 2. 文档字段

`SupDocument` 新增只读声明字段，旧文档缺省行为不变：

- `approvedAt`：ISO-8601 批准时间。
- `approvalId`：审批/评审记录引用。
- `supersedes`：被本版本替代的文档 id。

`Revision`、`Source`、`Version`、`Status`、`Links` 语义保持兼容。

## 3. 状态机

新增 `SupDocumentLifecycle`：

| 当前 | 迁移 | 目标 | 附加要求 |
| --- | --- | --- | --- |
| Draft | SubmitForReview | In review | actor 非空 |
| In review | Approve | Approved | actor、`approvalId`、ISO `approvedAt` 均非空 |
| In review | ReturnToDraft | Draft | actor 非空；清空批准字段 |
| Approved | Release | Released | actor 非空 |
| Approved | Obsolete | Obsolete | actor 非空 |
| Released | Obsolete | Obsolete | actor 非空 |

其他组合全部拒绝，包括 `Draft → Approved`、`In review → Released`、`Obsolete → *`。每次迁移写入 `status`、`approvedBy`、`approvedAt`、`approvalId`，并追加审计事件 `document.transition`。

团队审批模式开启时，`Approve` 还必须通过 `ApprovalKind.DocumentApproval` 门禁；审批请求带 `subject = documentId`，`ApprovalGate` 要求 subject 与 revision 同时匹配，因此批准文档 A 不会解锁文档 B。历史请求没有 subject 时只接受 `revision#documentId` 的兼容编码。四眼规则仍由团队服务执行。

## 4. 写入与冲突

`SupDocumentEditor` 只重写匹配 id 的 `polypane-doc` 块，保留周围 Markdown、换行风格和 BOM；找不到块或字段非法时明确报错。写入沿用现有 Markdown 原子写与扫描刷新。

## 5. 版本差异

`TraceDocumentDiff` 比较当前 Markdown 与基线 `SourceDocuments`：

- 输出 Added / Removed 行、旧行号与新行号、摘要与截断标记。
- UI 以 `+ path:newLine`、`- path (baseline):oldLine` 展示；没有变化时明确说明。
- 文档不在冻结基线中时返回空结果，不伪造差异。

## 6. 从基线新建 Draft

`SupDocumentDrafts`：

- `NextVersion` 递增最后一段版本号，空版本从 `0.1` 开始。
- `UniqueId` 在已有 id 冲突时追加 `-2`、`-3`。
- 新 Draft 使用新 id、`supersedes`、清空的批准字段，复制 `processes`、`evidenceType`、`owner`、`links` 和 `externalRef`。
- 只新建文件，不覆盖基线；写入后重新扫描并选中新 Draft。

## 7. 记录骨架

`OrganizationEvidenceTemplateCatalog` 提供六个模板：项目计划（MAN.3）、风险登记（MAN.5）、QA 计划（SUP.1）、问题记录（SUP.9）、变更请求（SUP.10）、配置管理（SUP.8）。

骨架为 `Draft`、`owner` 为空、无 `approvedBy`/`approvedAt`/`approvalId`，并列出待填字段。只有用户点击 `Create skeleton` 才写文件；工具不补充结论。

## 8. 界面

文档列表支持选中，选中后显示 `DOCUMENT LIFECYCLE`：

- Actor、审批引用、ISO 批准时间输入。
- Submit / Approve / Return / Release / Obsolete 按钮；非法迁移返回明确原因。
- “Local mode records a declared reviewer…” 常驻提示。
- Version diff、Draft from baseline、Request team approval。
- `EVIDENCE DRAFT SKELETON` 模板选择、记录 id 与 Create skeleton。

## 8.1 GP 2.1 / 2.2 目录细化

`Aspice31EvidenceCatalog` 升级为 `aspice31-evidence-2`：

- 22 个过程都列出 ASPICE 3.1 的 12 条通用实践：GP 2.1.1–2.1.6 与 GP 2.2.1–2.2.6，各带标题与证据期望。
- 通用实践是评审核对项，不产生分数、通过标志或自动合规结论；证据 slot 与 GP 的组级映射保持不变。
- 目录只描述证据期望，不从工具行为反推 GP 已满足。
- 旧基线保留其冻结版本；复算只检查其引用的 slot 是否仍存在，不因目录版本号升级而误判不一致。

## 9. 验收
1. 字段解析与旧文档兼容。
2. 状态机允许链、拒绝跳步；Approve 缺 actor/引用/时间被拒；Return 清空批准。
3. 编辑器只改目标块，保留换行与 BOM。
4. 差异行号正确，无变化与缺失基线分别有明确结果。
5. 从基线新建 Draft 使用新 id、递增版本与 `supersedes`，基线不变。
6. 骨架为 Draft 且无批准字段；缺失字段可提示。
7. 团队审批开启时 Approve 走门禁并保留四眼规则；本地模式只声明 reviewer。
8. 全量测试通过、零警告；真实 Avalonia 渲染覆盖 1500×900 与 960×620，无横向溢出。

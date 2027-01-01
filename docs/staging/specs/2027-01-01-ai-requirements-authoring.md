# AI 辅助需求获取与证据落盘（需求说明书 + 任务计划）

- 状态：提案（待评审）
- 版本：草案 1
- 目标读者：产品负责人、ASPICE 审核接口人、维护者
- 关联：`2027-01-01-approval-signing.md`（签名/审计/闸门）、`2027-01-01-documents-in-processes-tree.md`（文档归位）

## 1. 结论：可行，但必须把「AI 只能提案、人只能确认」写死在链路里

技术上可行，且仓库里已经具备大部分地基：

| 已有能力 | 位置 | 对本需求的意义 |
| --- | --- | --- |
| AI 只产出草稿/意见，不写文件、不改生命周期 | `AiAssistant`（`DraftAsync`/`ReviewAsync`/`AskAsync`/`ProposeAsync`） | 天然满足「AI 不能自己定稿」 |
| 提案先校验再给用户看 Apply | `AiProposalParser` + `AiProposalText.Apply`（锚定替换 + 唯一性校验） | 人工确认前的技术兜底 |
| 写入前哈希冲突检测 | `TraceWriteGuard`、`WriteMarkdownAsync(expectedHash)` | 防范「确认的内容」与「落盘的内容」不一致 |
| 文档生命周期 | `SupDocument`（Draft/In Review/Approved/Released/Obsolete） | 证据文档的状态机已存在 |
| 审批签名 | `TraceApprovalClaim`（contentHash/decision/actor/at）、ECDSA 密钥与信任列表 | 确认动作本身可签名，改动即 stale |
| 防篡改审计链 | `TraceAuditEntry`（哈希链 + 锚定）、`TraceGate` | 确认/驳回/落盘都可进链，CI 可校验 |
| ASPICE 证据目录 | `Aspice31EvidenceCatalog`（SlotId/EvidenceType/GP 组/维度/责任角色） | 需求文档可直接映射到证据槽位 |

**真正的缺口**不是"让 AI 写文档"，而是三件工程化的事：

1. **结构化获取**：把对话变成受控的槽位收集，而不是一段自由散文；
2. **逐条人工确认**：确认的对象是单条需求（含属性、验收准则、追溯），不是整篇文档；
3. **证据自证**：审核员能独立验证「这条需求是谁、在什么时候、基于哪次 AI 输出、确认了什么版本」。

所以本提案的核心不是新模型能力，而是**一条可审计的确认链路**。

## 2. 术语

- **候选需求（candidate）**：AI 或人产出、尚未确认的需求条目，只存在于会话中，不落盘。
- **确认（confirm）**：具名人员对某条候选需求的明确接受，产生的记录不可编辑、只能追加。
- **证据记录（reqgen record）**：一次生成→确认过程的结构化留痕，与需求同仓库、同提交。
- **槽位（slot）**：需求条目必须填齐的字段集合，见 §4.2。

## 3. 用户故事

1. 作为系统工程师，我能用对话把客户口头需求逐步问清，AI 每轮只追问缺失的槽位，不替我编造。
2. 作为确认人，我逐条看到「需求正文 / 验收准则 / 验证方法 / 父级追溯 / 目标流程」，可以改写、驳回或接受。
3. 作为确认人，只有我点确认之后，文件才会落盘，且落盘内容与我确认的哈希一致。
4. 作为审核员，我能从任一需求条目追溯到：谁确认、何时确认、AI 模型与提示模板版本、确认时看到的内容哈希、被驳回的版本及理由。
5. 作为维护者，我能在没有 AI（离线/未配置 Key）的情况下走同一条确认链路，只少了对话辅助。

## 4. 功能需求

### 4.1 FR-1 需求获取会话

- FR-1.1 会话以「目标流程（SYS.1/SYS.2/SWE.1…）+ 条目类型 + 父级条目」为起点创建，三者必填。
- FR-1.2 每轮 AI 输出仅允许：`ask`（补问缺失槽位）、`propose`（给出候选条目）、`summary`（阶段小结）三种结构化动作之一，不接受自由 Markdown 作为落盘依据。
- FR-1.3 候选条目必须填齐 §4.2 的全部必需槽位才能进入确认队列；缺项时只能继续追问。
- FR-1.4 会话可保存与恢复（断点续传），保存位置同 §5.1，重启后继续。
- FR-1.5 会话全程记录轮次、模型标识、提示模板版本、每轮输出哈希。

### 4.2 FR-2 需求条目槽位（证据最小集）

必需：

- `id`（`SYS-REQ-0042` 形式，按流程前缀分配，冲突即拒绝）
- `title`（一句话）
- `description`（正文，Markdown）
- `acceptance`（可验证的验收准则，至少 1 条）
- `verification`（`inspection`/`analysis`/`test`/`demonstration`，与现有 `Verification` 枚举一致）
- `process`（如 `SYS.2`）
- `owner`（责任人）

可选：`links`（父级需求/利益相关方需求）、`rationale`、`tags`、`priority`。

- FR-2.1 验收准则必须是可判定的陈述；AI 给出的准则若无判定条件，确认界面必须标记，且不允许静默通过。
- FR-2.2 `links` 只允许指向已存在条目，且**必须人工勾选**，AI 只能给建议、不能自动建立（避免假追溯）。

### 4.3 FR-3 逐条确认

- FR-3.1 确认界面按条目列出：正文、验收准则、验证方法、父级链接、目标流程、AI 生成的第几轮、内容哈希。
- FR-3.2 提供三种决定：`accept` / `edit then accept` / `reject`，`reject` 必须填理由。
- FR-3.3 `edit then accept` 的编辑只允许改正文与验收准则；`id`/`process`/`owner` 改动视为新建条目。
- FR-3.4 确认动作记录：确认人、时间、决定、确认时内容哈希、会话 id、模型与模板版本、被驳回版本的哈希与理由。
- FR-3.5 确认记录不可编辑；后续修改只能产生新记录，旧记录保留（追加式）。
- FR-3.6 未确认的候选需求不得写入任何项目文件。

### 4.4 FR-4 落盘

- FR-4.1 确认后写入 `requirements/<process>/<ID>.md`（沿用既有归位规则：目录由模块决定，扩展名归一 `.md`）。
- FR-4.2 文件含 `polypane` 条目块（id/kind/processes/verification/owner/links）+ `polypane-doc` 文档块（status=`Draft`、version、approval_id）+ 正文与验收准则章节。
- FR-4.3 写入前后校验内容哈希：写入前记录期望哈希，写入时用 `WriteMarkdownAsync(expectedHash)`；不一致则中止并提示重扫，不覆盖。
- FR-4.4 新建条目的初始状态固定为 `Draft`；AI 与工具都不得代填 `Approved`/approval 字段。
- FR-4.5 落盘后自动触发重扫，侧边栏与 ITEMS 立即可见（沿用现有归位与导轨规则）。

### 4.5 FR-5 证据记录

- FR-5.1 每条确认需求生成一份 `polypane.reqgen/1` 记录，字段见 §5.2。
- FR-5.2 记录写入 `.polypane/trace/reqgen/<ID>.json`，**随仓库提交**（审核需要它与需求同版本）。
- FR-5.3 记录同时写入审计链：`requirement.confirm`（含 ID、内容哈希、actor、session id）。
- FR-5.4 记录只追加；同一 ID 多次变更形成有序序列，最后一条为当前有效记录。
- FR-5.5 记录缺失或哈希不匹配时，闸门按「证据不足」处理（见 FR-6）。

### 4.6 FR-6 审计与闸门

- FR-6.1 `TraceGate` 新增规则：`reqgen.missing`（需求条目无确认记录）、`reqgen.stale`（记录哈希与文件不符）、`reqgen.rejected`（当前版本对应的是被驳回的草案）。
- FR-6.2 三条规则默认 `warning`，可在 `.polypane/trace/gate.json` 提升为 `error`；提升后 CI 失败。
- FR-6.3 审核视图：单条需求详情页展示「确认人 / 时间 / 模型 / 模板版本 / 会话轮次 / 历史决定」，并支持导出。
- FR-6.4 现有导出包（HTML/DOCX/XLSX/PDF）增加「需求确认记录」小节；ReqIF 导出保留需求属性并额外带上确认摘要。
- FR-6.5 审计链被篡改或锚定失败时，确认动作必须拒绝执行（不产生新记录），避免污染链条。

### 4.7 FR-7 无 AI 降级路径

- FR-7.1 未配置 AI 或调用失败时，同一会话界面允许人工直接填写槽位并确认，产生结构相同的容器与确认记录（`model` 记为 `manual`）。
- FR-7.2 AI 调用失败必须明确显示原因（配置、网络、模型拒绝），不得静默降级为「无草稿」而让人以为 AI 已给出内容。

## 5. 数据契约

### 5.1 会话存储

`.polypane/trace/reqgen/sessions/<sessionId>.json`：`schema`、`createdAt`、`createdBy`、`process`、`itemKind`、`parents`、`turns[]`（`role`、`at`、`action`、`model`、`templateVersion`、`contentHash`、`payload`）、`candidates[]`（槽位快照 + `state`）。

会话默认不进提交（属于工作过程），确认后生成的证据记录才进提交；可由项目配置改为强制提交。

### 5.2 证据记录

```json
{
  "schema": "polypane.reqgen/1",
  "requirementId": "SYS-REQ-0042",
  "process": "SYS.2",
  "sessionId": "2027-01-01T10-22-31Z-7f3a",
  "model": "deepseek-chat",
  "templateVersion": "requirement-elicitation/1",
  "turns": 6,
  "generatedBy": "ai",
  "decisions": [
    {"turn": 3, "decision": "rejected", "contentHash": "sha256:…", "by": "zhang", "at": "2027-01-01T10:31:02Z", "reason": "验收准则不可判定"},
    {"turn": 4, "decision": "edited", "contentHash": "sha256:…", "by": "zhang", "at": "2027-01-01T10:33:40Z"},
    {"turn": 5, "decision": "accepted", "contentHash": "sha256:…", "by": "zhang", "at": "2027-01-01T10:34:12Z"}
  ],
  "confirmedBy": "zhang",
  "confirmedAt": "2027-01-01T10:34:12Z",
  "contentHash": "sha256:…",
  "documentHash": "sha256:…",
  "documentFileHash": "sha256:…",
  "links": ["STKH-001"]
}
```

- `contentHash` 指需求条目块内容；`documentHash` 指「正文 + `polypane` 条目块」的哈希（**排除 `polypane-doc`**，因此审批状态与文档版本变化不会让确认失效）；`documentFileHash` 指落盘文件整文哈希，仅用于写入前拒绝覆盖他人改动。
- 记录不含提示词原文与完整对话文本（体积与保密考虑）；只保留模板版本、模型、轮次与哈希。对话文本留在会话文件。

### 5.3 ASPICE 证据映射

| ASPICE 关注点 | 证据来源 |
| --- | --- |
| SYS.1 需求获取（利益相关方需求被收集并达成一致） | 会话轮次 + 确认决定序列 + `links` 指向 STKH 条目 |
| SYS.2 系统需求分析（需求被分析、结构化、可验证） | 槽位（验收准则、验证方法、属性齐全） |
| SYS.3/SYS.4/SYS.5 双向追溯 | `polypane` 块 `links` + 现有图引擎与 gap 检查 |
| SUP.7 文档与配置管理 | `polypane-doc` 状态、版本、`approval_id`、签名 |
| SUP.1 质量保证 | `TraceGate` 的 `reqgen.*` 规则、CI 结果 |
| GP 2.1/2.2（过程执行与工作产品管理） | `Aspice31EvidenceCatalog` 槽位匹配 + 审计链 |

## 6. 非功能需求

- NFR-1 可自证：审核员离线只凭仓库内容（需求文件 + `.polypane/trace/reqgen/` + 审计链 + 签名）即可复核确认链，不依赖本应用运行。
- NFR-2 不可伪造：确认记录与审计链、签名共用同一信任根；无密钥者无法补造记录。
- NFR-3 幂等：同一候选重复确认不产生重复记录（按内容哈希去重）。
- NFR-4 性能：单条确认到落盘 < 2 s（不含模型响应）；100 条批量确认可中断、可续。
- NFR-5 隐私：向模型出站的内容限定为槽位与必要上下文，界面需在首次配置时明示出站字段；不发送全仓内容。
- NFR-6 可移植：Windows/macOS 行为一致；无 AI 时全链路可用。

## 7. 非目标

- 不做需求自动编号的"智能命名"；编号由流程前缀 + 序号确定，冲突即拒绝。
- 不让 AI 判定合规、给出评分或代表审核结论（沿用现有 AI 边界）。
- 不自动建立追溯链接。
- 不替代既有 SUP.7 审批：本流程产出 `Draft` 文档，审批仍需人工签名（`document.sign`）。
- 不做多人实时协作编辑；并发写入沿用哈希冲突检测。

## 8. 风险与对策

| 风险 | 对策 |
| --- | --- |
| AI 编造验收准则，看起来合规但不可验证 | FR-2.1 标记 + 确认界面强制人工过目；导出时标注来源为 AI 草稿 |
| 证据记录被视为"AI 自动审批" | 记录明确区分 `generatedBy` 与 `confirmedBy`；无签名不算批准 |
| 会话文件体积膨胀 | 会话不进提交（默认），只保留哈希与轮次摘要 |
| 审核员不认自定义格式 | 提供导出与字段说明文档；记录 schema 版本化 |
| 模型/提示模板升级导致历史不可比 | 记录 `templateVersion` 与 `model`；模板变更走版本号 |

## 9. 任务计划

按里程碑交付，每个里程碑都可独立验收；M1–M2 纯 Core，M3 起涉及 UI（按 AGENTS.md 的 UI 门槛走真机验收）。

### M1 数据契约与解析（Core）

| # | 任务 | 交付物 | 验收标准 |
| --- | --- | --- | --- |
| 1.1 | 定义 `ReqGenSession`/`ReqGenCandidate`/`ReqGenDecisions` 记录与 `polypane.reqgen/1` schema | `PolyPane.Core/Traceability/Ai/ReqGen*.cs` | 序列化往返一致；未知字段报错而非忽略 |
| 1.2 | 槽位校验器（必需项、验收准则可判定性、id 冲突） | `ReqGenValidator` | 缺项/重复 id/空验收准则各有单测；错误信息可定位 |
| 1.3 | 会话与记录的读写（原子写、追加语义） | `ReqGenStore` | 并发写不互相截断；只追加不覆盖 |
| 1.4 | 证据记录与审计链联动（`requirement.confirm` 等动作常量） | `TraceAuditActions` 扩展 | 审计条目含 ID/哈希/actor；链校验通过 |

### M2 会话引擎（Core）

| # | 任务 | 交付物 | 验收标准 |
| --- | --- | --- | --- |
| 2.1 | 结构化动作协议（`ask`/`propose`/`summary`）与解析器 | `RequirementElicitationPrompt` + parser | 非法结构被拒；自由 Markdown 不进候选 |
| 2.2 | 提示模板 `requirement-elicitation/1`（只追问缺失槽位、不编造、不出站全仓） | 模板常量 + 版本号 | 模板版本写入会话与记录 |
| 2.3 | 多轮会话编排（缺口计算 → 追问 → 候选生成） | `ReqGenSessionEngine` | 槽位填齐前不产出可确认候选；断点续传后状态一致 |
| 2.4 | 无 AI 降级（`model=manual`） | 同一引擎的手工入口 | 无 Key 时可完成全流程并产生等价记录 |

### M3 确认与落盘（Core + UI）

| # | 任务 | 交付物 | 验收标准 |
| --- | --- | --- | --- |
| 3.1 | 确认服务（逐条 accept/edit/reject，写记录 + 审计） | `ReqGenConfirmService` | 未确认不写文件；驳回必填理由；重复确认幂等 |
| 3.2 | 落盘器（`requirements/<process>/<ID>.md`，双块 + 期望哈希写入） | `ReqGenWriter` | 哈希不符即中止且不覆盖；扩展名/目录符合归位规则 |
| 3.3 | 确认面板（条目卡、diff、决定按钮、驳回理由） | `RequirementReviewDialog` | 每条显示哈希与轮次；三种决定均可达；键盘可用 |
| 3.4 | 会话面板（对话 + 缺口清单 + 候选列表） | `RequirementSessionPanel` | 缺口实时更新；断点恢复；错误显式提示 |
| 3.5 | 落盘后联动（重扫、侧边栏定位、选中新条目） | `TraceExplorerViewModel` 扩展 | 落盘后树中立即可见且被选中 |

### M4 审计视图与闸门（Core + UI）

| # | 任务 | 交付物 | 验收标准 |
| --- | --- | --- | --- |
| 4.1 | `reqgen.missing`/`stale`/`rejected` 三条闸门规则 | `TraceGate` 扩展 | 三态各有测试；可配 severity |
| 4.2 | 需求详情页的「确认记录」区块（人/时间/模型/模板/历史决定） | Trace 视图 | 无记录时明确显示"无确认记录" |
| 4.3 | 导出扩展（HTML/DOCX/XLSX/PDF 小节 + ReqIF 摘要） | 现有导出器 | 导出含确认人与时间；字段缺失时导出有说明 |
| 4.4 | 审核说明文档（字段含义、如何复核、如何验证链） | `docs/` 说明 | 外部审核人可按文档独立复核 |

### M5 硬化与发布

| # | 任务 | 交付物 | 验收标准 |
| --- | --- | --- | --- |
| 5.1 | 端到端测试（临时仓库：会话→确认→落盘→闸门→导出） | 测试用例 | 覆盖 accept/edit/reject/manual/并发改文件 |
| 5.2 | Windows 真机验收（面板布局、弹窗、键盘流） | 验收包 | 维护者真机确认；headless 不声称已验证 |
| 5.3 | 规格归档与发布说明（含未验证项披露） | 发布 | `ship.sh` + `release.sh` 流程 |

依赖顺序：M1 → M2 → M3 → M4 → M5；M4.1 可与 M3 并行（只依赖 M1 的记录格式）。

## 10. 待决策（需产品/审核接口人拍板）

1. **证据记录是否必须随仓库提交**：默认"确认后进提交"，但若项目不允许二进制/生成物入库，需要改为"仅审计链"。
2. **确认人身份强度**：只记具名 actor（现方案），还是强制要求 ECDSA 签名（复用 `TraceApprovalClaim`，强度高但需要分发密钥）。
3. **会话文件保留策略**：默认不提交、本地保留 30 天；是否要求全量留档以支撑 SYS.1 过程审核。
4. **批量确认**：允许一次确认多条（效率）还是强制逐条（审核更严）。
5. **验收准则的可判定性如何自动检查**：只做启发式标记（不做硬判定，建议），还是引入需求语法校验（成本高）。

## 11. 最小可行切片（建议先做）

若只想先验证价值，建议只做 **M1 + M3.1/3.2 + 4.1** 的一条窄链路：单人、单条需求、手工填槽位（不接 AI）→ 确认 → 落盘 → 证据记录 → 闸门校验。跑通后再接 M2 的对话能力。这样在没有模型依赖的情况下，先把「可审核的确认链」立起来，AI 只是加速器而不是前提。

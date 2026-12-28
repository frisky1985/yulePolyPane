# AI 助手面板：问答与提案修改

- 版本：v2.28.0（目标）
- 前置：v2.27.0 的 `AI draft` / `AI review` 与 OpenAI 兼容客户端
- 设计修订：对话面板上线后，`AI draft` / `AI review` **保留原设计与原位置**（AUTHORING 卡片 / 文档面板），作为最快的一步式 AI 入口；抽屉只是补充，不吸收它们。
- 关联：[路线图](../../ROADMAP.md)、[AI 入口与配置（三入口并存与配置界面）](./2026-12-28-ai-entry-points-and-config.md)

## 1. 目标

在既有 `AI draft` / `AI review` 之外，提供一个可随时召唤的 AI 助手面板：

- **Ask**：围绕当前文档与选中条目连续问答，回答尽量附 `file:line`，上下文没有依据时明确说不知道。
- **Propose changes**：按用户 prompt 生成**修改提案**，展示 diff，人工确认后才写盘。
- 面板明确展示它是“看到了哪些内容”的（上下文标签），用户可增删。
- `AI draft` / `AI review` **保持原位、保持原设计**，是全局最快的 AI 入口：一次点击即可，不需要挑上下文、不需要写 prompt；抽屉只是多了一个“能追问”的入口，不替代它们。

## 2. 非目标

- 不让模型自主循环调用工具、自由读写文件、执行命令或自动审批。
- 不把 `AI draft` / `AI review` 迁入抽屉、合并进对话，或改成“先写 prompt 再生成”的流程；它们继续留在 AUTHORING 卡片与文档面板。
- 不做跨文档批量修改、全项目检索（RAG）与向量库。
- 不生成合规分数、通过率、批准结论或不存在的证据。
- 不把对话内容写入项目，也不把完整 prompt/正文写入审计。

## 3. 分层与组件

沿用现有 `PolyPane.Core/Traceability/Ai` 的边界：Core 负责提示词、协议、校验与纯文本变换；App 负责状态与交互；写盘仍由既有链路完成。

### 3.1 Core 新增

| 组件 | 职责 |
| --- | --- |
| `AiConversation` | 会话内存消息列表，按条数截断（保留系统提示 + 最近 12 条），不落盘 |
| `AiContextSnapshot` | 本次请求的上下文：文档 id/路径/正文、选中条目、直接上下游、相关诊断；可计算 `ContextHash` |
| `AiChatRequest/Result` | Ask 模式入参与结果（Markdown 回答、模型名、内容哈希） |
| `AiProposalRequest` | 上下文 + 用户指令 + 目标文档正文的 `ProseHash` |
| `AiProposal` | `{ summary, documentId, edits[] }`，`edits[]` 为 `{ find, replace }` 锚定替换 |
| `AiProposalParser` | 严格解析模型 JSON；形状不符即拒绝，不做“尽力修补” |
| `AiProposalApplier` | 在原文上做受控替换，返回新全文或明确失败原因 |
| `AiProjectConfigStore.SaveAsync` | 原子写 `ai.json`（仅 provider/baseUrl/model），写前用同一套 `Validate()` 兜底 |
| `EncryptedAiKeyStore` | 按项目分键保存 key：Windows DPAPI（CurrentUser），其他平台 `0600` 私有文件，位置在用户目录而不在仓库内 |
| `LayeredAiKeyStore` | 读取顺序 env → 加密存储 → 旧明文，写入固定落到加密存储 |

`IAiAssistant` 增加两个方法：`AskAsync` 与 `ProposeAsync`。`AiProposalApplier` 保持为独立的纯函数类，不挂在助手接口上，便于无网络单测。

**正文区与 `ProseHash`**：正文区指文档中所有围栏代码块之外的文本；`ProseHash` 是正文区按原换行拼接后的 SHA-256。所有围栏块（含 `polypane` / `polypane-doc` 与其他代码块）一律不可编辑，比只锁声明块更严格。

### 3.2 App 新增

- `TraceExplorerViewModel` 增加会话集合、当前上下文标签、提案状态与 `Apply`/`Discard` 命令。
- `TraceExplorerViewModel` 增加 `ConfigureAiCommand`：打开 `AiSettingsDialog`，就地写 `ai.json` + 加密 key 并刷新 `HasAi`/`HasAiKey`；对话框经委托注入，便于无窗口测试。
- 视图中新增右侧抽屉式 AI 面板（`AIDrawer`），默认关闭，覆盖在右栏之上，不改变既有栏宽与滚动结构。
- 召唤入口：工具栏 `AI`、命令面板 `ai`，以及文档面板 `Ask AI` / `Propose changes`。

## 4. 交互流程

### 4.1 召唤与上下文

1. 点击 `AI` 打开面板。工具栏入口**常驻显示**，未配置时面板给出配置位置与示例，`Send` 禁用。
2. 上下文标签可移除；`+ Context` 可从当前条目、上下游、诊断中添加。
3. 面板顶部固定显示一行事实说明：模型只看到标签列出的内容。

### 4.2 Ask

- 用户提问 → 组装 `AiContextSnapshot` → 调用 `AskAsync`。
- 回答按 Markdown 渲染，保留模型给出的 `file:line`；无依据时提示“上下文未包含该信息”。
- 同一会话连续追问复用 `AiConversation`，但不跨文档自动继承旧上下文，需用户显式添加。

### 4.3 Propose changes

1. 用户输入修改要求（例如“把第 3 节验收标准改成可测量表述”）。
2. 组装请求：目标文档正文 + `ProseHash` + 用户指令。
3. 模型返回 `AiProposal`，Core 校验后交给界面。
4. 界面展示每条 `find → replace` 的 before/after diff 与 `summary`。
5. 用户点击 `Apply`：重新读取磁盘文件，若 `ProseHash` 已变化则拒绝并提示重新生成；否则应用替换、原子写盘、重扫、写审计 `ai.apply`。
6. 用户点击 `Discard`：仅清空提案，磁盘不变。

### 4.4 与既有 Draft / Review 的关系

- 三者共用 `HasAi` 门控、`IsAiBusy` 互斥与同一个 `AiAssistant` 实例。
- 抽屉 `SHORTCUTS` 行提供 `Draft item` / `Review document` 两个副本指令，效果与 `AI draft` / `AI review` 一致，直接调用同一命令，不复制逻辑；它们是**副本入口**，不是把原入口搬进面板。可见性沿用原入口条件（`IsAuthoring` / `HasSelectedDocument`）。
- 原入口继续在各自位置常驻：`AI draft` 在 AUTHORING 卡片、`AI review` 在文档面板；抽屉关闭时两者照常可用。

### 4.5 三种入口并存：`AI draft` / `AI review` / AI 对话

三套设计同时保留，各按使用习惯选择，**互不替代、互不迁移、互不合并**：

| 入口 | 位置 | 适合的用法 | 写盘边界 |
| --- | --- | --- | --- |
| `AI draft` | AUTHORING 卡片（左栏，选中条目/模板上下文） | 直接要一版正文草稿，一次点击 | **不写盘**；仍由人工点 `Create Markdown` 经 `TraceTemplateWriter` 落盘，且保持 `Draft` |
| `AI review` | 文档面板（选中受控文档） | 直接要一次审阅结论 | **不修改**文件、生命周期、基线；只有建议文本 |
| AI 对话（`AI` 入口 + 抽屉） | 工具栏 `AI`，抽屉覆盖右栏 | 追问、比较、持续对话、`Propose changes` 后看 diff 再 `Apply` | 对话不写盘；只有 `Apply` 才落盘，且受 `ProseHash` 校验 |

设计要点：

- **零上下文准备**：不需要打开抽屉、不需要添加上下文标签、不需要写 prompt；点在哪儿就用哪儿的上下文（当前条目 / 当前文档）。
- **与对话的分工**：想“直接要一版草稿或一次审阅”用快捷入口；想“追问、比较、让它改文案”再用 `Ask` / `Propose changes`。三种入口并存，用户按习惯选。
- **同一套安全边界**：项目内容按不可信数据处理；拒绝生成声明块、合规分数与虚假证据；`AI review` 永远不改文件。
- **同一套门控**：未配置时 `AI draft` / `AI review` / `Ask AI` / `Propose change` 仍然常驻，点击先弹出 AI 配置框，保存后同一次点击继续完成原动作（v2.31.1 起；v2.28.1 的「按 `HasAi` 隐藏」已废止，因为它会让用户以为入口消失）；配置无效时抽屉给出配置位置与原因。
- **审计不变**：`ai.draft` / `ai.review` 只记模型、目标、哈希与结果，不记 prompt 与正文。
- **不重复实现**：抽屉内的副本指令直接调用同一命令，逻辑只有一份。

## 5. 提案协议

模型只返回 JSON：

```json
{
  "summary": "把第 3 节验收标准改为可测量表述",
  "documentId": "DOC-SRS",
  "edits": [
    {
      "find": "系统应尽快响应。",
      "replace": "系统应在 200 ms 内响应，并在 1 s 内完成告警上报。"
    }
  ]
}
```

应用侧校验（任一条不满足即整份拒绝，不做部分应用）：

1. `documentId` 与目标文档一致。
2. `edits` 非空，`find` 非空。
3. 每条 `find` 在**正文区**（所有围栏代码块之外）**恰好出现一次**；0 次或多次均拒绝并指出具体条目。
4. `find` 不得跨围栏边界，`replace` 不得包含围栏起始行。
5. 应用前后 `polypane` / `polypane-doc` 块逐字节不变（应用后做一次结构比对，失败即回滚内存结果）。
6. 应用前重新校验磁盘文件的 `ProseHash`，与提案基线一致才继续。

`ApplyProposal` 是实现上述规则的纯函数，便于无 UI 单测。

## 6. 审计与隐私

新增动作：

| 动作 | 记录内容 |
| --- | --- |
| `ai.chat` | 模型名、上下文哈希、消息条数 |
| `ai.propose` | 模型名、文档 id、基线 `ProseHash`、提案哈希、条目数 |
| `ai.apply` | 文档 id、应用前后文件哈希、条目数、结果 |

- 不记录密钥、完整 prompt、对话正文或替换文本。
- 对话仅在内存中，关闭面板或切换项目即清空，不写入 `.polypane`。

## 7. 配置与降级

### 7.1 配置文件

- `.polypane/trace/ai.json` 只保存 `provider` / `baseUrl` / `model`，由 `AiProjectConfigStore.SaveAsync` 原子写入（UTF-8 无 BOM、camelCase、先写临时文件再替换）。
- key 永不进入该文件、日志、审计与导出。

### 7.2 密钥存储

| 平台 | 位置 | 保护方式 |
| --- | --- | --- |
| Windows | `%LOCALAPPDATA%\PolyPane\secrets\ai-key.dpapi` | DPAPI `CurrentUser`，密文按项目根目录分键 |
| 其他 | `<LocalApplicationData>/PolyPane/secrets/ai-key` | 仅所有者可读的 `0600` 文件（与 DPAPI 能力边界一致，不伪装加密） |

- 读取顺序：`POLYPANE_AI_KEY` → 加密存储 → 旧明文 `.polypane/trace/ai-key`（向后兼容，只读）；写入只落到加密存储。
- 已有明文 key 的项目无需迁移即可继续使用，用户下次在对话框里保存时才切到加密存储。

### 7.3 配置界面

- 抽屉设置面板增加 `Configure`；`Recheck` 重读后若 `baseUrl` / `model` 缺失、或没有可用 key，自动打开同一对话框。
- 字段：Base URL、Model、API key（`PasswordChar` 掩码，不可复制明文）。已有 key 时留空表示保留，徽标显示 `Stored`。
- 校验：Base URL 必须是绝对 http(s) 且不带 query/fragment；Model 必填；非 loopback 地址必须填 key（`127.0.0.1` / `localhost` 视为本机可免认证）。
- `Save` 成功才关闭对话框，随即写 `ai.json` + 加密 key，并重算 `HasAi` / `HasAiKey`；`Cancel` / 校验失败不产生任何文件。
- 状态文案只说“已配置、key 存在哪里、是否已存”，不显示 key 的任何片段。

### 7.4 降级与既有行为

- 工具栏 `AI` 入口常驻：未配置或配置无效时，抽屉展示配置路径、示例 JSON、密钥方式、`Configure` 与 `Recheck`，`Send` 禁用；`AI draft` / `AI review` / `Ask AI` / `Propose change` 同样常驻，未配置时点击先打开配置框（v2.31.1）。
- 配置仅在扫描该文件夹后生效；首次使用需先扫描项目。
- 服务失败、超时、返回非法 JSON 时：面板显示具体错误，不改动任何文件，不留在“半提案”状态。
- 所有请求可取消；`IsAiBusy` 期间禁止并发提交。

## 8. 错误处理

| 情况 | 行为 |
| --- | --- |
| HTTP 非 2xx | 显示状态码与错误摘要，不含密钥 |
| 返回非 JSON / 形状不符 | 提示“提案格式无效”，展示原始摘要，不应用 |
| `find` 不唯一或未命中 | 拒绝整份提案并指出第几条 |
| 磁盘文件已被修改 | 拒绝应用，提示重新生成提案 |
| 写盘失败 | 如实报告，保留提案供重试 |
| 用户取消 | 丢弃响应，恢复可输入状态 |

## 9. 测试计划

Core：

- `AiProposalParser`：合法 JSON、缺字段、`edits` 为空、多余类型、代码围栏包裹。
- `AiProposalApplier`：单条/多条替换、`find` 未命中、`find` 重复、`find` 落在围栏内、`replace` 含声明块、围栏字节不变、`ProseHash` 不匹配。
- `AiConversation`：截断规则、上下文不跨文档自动继承。
- `AiAssistant`：Ask/Propose 的请求形状、`provider` 不进入请求体、错误不泄露密钥、声明块拒绝。
- `AiProjectConfigStore.SaveAsync`：往返读写、camelCase 落盘、非法地址拒绝且不留文件、文件内不含 key。
- `EncryptedAiKeyStore`：往返、按项目分键、删除单个项目不影响其他项目、密钥文件不在项目目录内、Unix 下 `0600`、Windows 下密文不包含明文。
- `LayeredAiKeyStore`：env 优先、旧明文可读、新写入只落加密存储。

App：

- 无配置时面板与入口隐藏；有配置时命令接线正确。
- 生成提案后磁盘不变；`Apply` 后文件更新一次、状态与基线不变、重扫被触发。
- 手工改动文件后 `Apply` 被拒绝。
- 取消请求后恢复输入状态，不产生提案。
- 快捷入口保住原设计：`AiDraftCommand` 只改 BODY、磁盘哈希不变；`AiReviewCommand` 只产建议、文件与基线不变；两者在抽屉从未打开时同样可用，且与抽屉内副本指令走同一命令。
- `Recheck` 在缺地址或缺 key 时打开配置框；保存后 `HasAi`/`HasAiKey` 为真、`ai.json` 存在且不含 key、状态文本不含 key；取消时项目目录不新增任何文件。
- 地址与 key 均已存在时 `Recheck` 不再弹框，只刷新状态。
- 配置框校验：远程地址空 key 被拒；已有 key 留空可保存；loopback 地址空 key 可保存；key 输入框必须是掩码。
- 抽屉同时保留对话形态（`Ask` / `Propose changes` / `Send`）与 `Draft item` / `Review document` 副本，副本命令与原按钮指向同一 `AiDraftCommand` / `AiReviewCommand`。

## 10. 验收标准

1. 任意时刻可用工具栏或命令面板打开 AI 面板，并能看到当前上下文标签。
2. 能围绕同一文档连续追问，回答带来源位置；缺依据时明确说明。
3. 输入修改要求只产生提案，磁盘与基线不变。
4. diff 可逐条检查，`Apply` 后文件仅按提案变化并重扫。
5. 声明块在任何提案中都无法被修改；外部改动能阻止应用。
6. 无配置、离线、服务异常时，工具栏 `AI` 仍可打开并说明原因；原有功能完全不受影响。
7. 抽屉从未打开过的会话里，`AI draft` 仍能在 AUTHORING 卡片一次点击回填 BODY 且不写盘（磁盘哈希不变），随后 `Create Markdown` 才落盘并保持 `Draft`。
8. 抽屉从未打开过时，`AI review` 仍能在文档面板一次点击产出建议，文件、生命周期与基线字节不变。
9. 未配置的文件夹里点 `Recheck` 会弹出 AI 配置框；填写并保存后无需再手写 `ai.json` 即可用；`ai.json` 与界面文本都不含 key。
10. 三种入口并存：`AI draft`、`AI review` 与 AI 对话抽屉可在同一会话中交替使用，任一入口都不以隐藏或改写另一个为代价。

## 11. 风险

- **模型改写过度**：用锚定替换与“整份拒绝”策略约束，必要时用户只接受部分条目（首期通过重新生成实现，不做逐条勾选）。
- **上下文过长**：首期只带当前文档 + 直接相邻条目，会话截断在 12 条消息。
- **UI 拥挤**：抽屉覆盖而非改栏宽，避免再次破坏既有滚动预算。
- **快捷入口被抽屉吸走**：`AI draft` / `AI review` 明确保留原位，抽屉内只放副本指令；验收标准 7、8 用“抽屉从未打开”的前提守住这条。
- **密钥保护边界**：Windows 用 DPAPI；其他平台的等价能力不可用时退回 `0600` 私有文件，界面文案如实说明，不宣称已加密。
- **发布门槛**：抽屉与按钮属于 `*.axaml` 改动，发布前按 `AGENTS.md` 要求补渲染证据。

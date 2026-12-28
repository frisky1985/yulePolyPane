# AI 入口与配置：draft / review / 对话三入口并存与本地配置

- 状态：已实现，随 v2.31.1 发布（v2.31.0 首版把两个快捷入口按 `HasAi` 隐藏，用户实际只看到对话入口，v2.31.1 改为常驻）
- 前置：v2.27.0 的 `AI draft` / `AI review`，v2.28.0 的 AI 对话抽屉
- 关联：[路线图](../../ROADMAP.md)、[AI 助手面板](./2026-12-28-ai-chat-assistant.md)、[仓库约定](../../AGENTS.md)

本文按「用户要求」组织，把三套 AI 入口与本地配置的行为、边界与验收固定下来。对话协议、提案格式与审计字段仍以 [AI 助手面板](./2026-12-28-ai-chat-assistant.md) 第 5、6 节为准，本文不重复。

## 1. 用户要求（原话）

1. 「`/workspace/artifacts/demo-ai-assistant/index.html`我是指按这个设计保留AI draft和AI review按键」
   → 落到 AUTHORING 卡片与文档面板两个原位置，不改设计、不迁入抽屉。
2. 「另外，对AI配置那一块，需要增加AI配置的界面，当recheck后如果AI的地址和API key没有配置的话弹出配置框，用户填写完成后直接加密固化到配置里，密码要保密存储」
   → 落到 `AiSettingsDialog` 与 `EncryptedAiKeyStore`。
3. 「AI draft和AI review之外，还要保留AI chatbot的设计，都要保留下来，用户自行根据习惯使用」
   → 落到工具栏 `AI` 常驻入口与右侧对话抽屉，三套入口同时存在。

## 2. 目标与非目标

目标：

- 三套入口（一次点击的 `AI draft`、一次点击的 `AI review`、可追问的对话抽屉）同时可用，互不替代。
- 用户不再需要手写 `.polypane/trace/ai.json`：在界面里填地址、模型与 key 即可用。
- key 不出现在项目目录、`ai.json`、界面文本、日志与审计里。

非目标：

- 不把 `AI draft` / `AI review` 合并进对话，或改成「先写 prompt」的流程。
- 不做逐条勾选应用、跨文档批量修改、RAG/向量库。
- 不生成合规分数、通过率、批准结论或不存在的证据。
- 不在非 Windows 平台伪装加密（见 §5）。

## 3. 三种入口并存

| 入口 | 位置 | 一次点击后发生什么 | 写盘边界 | 可见性门控 |
| --- | --- | --- | --- | --- |
| `AI draft` | AUTHORING 卡片，与 `Create Markdown` 同排，右侧固定提示 `DISK: unchanged until Create Markdown` | 只把草稿正文回填 `BODY`，状态显示模型与内容哈希 | **不写盘**；仍由人工点 `Create Markdown` 经 `TraceTemplateWriter` 落盘并保持 `Draft` | 常驻；未配置时点击先打开配置框，保存后继续出草稿 |
| `AI review` | 文档面板生命周期动作行首位 | 只输出带 `file:line` 的建议列表 | **不修改**文件、生命周期与基线 | 常驻（选中受控文档时）；未配置时点击先打开配置框，保存后继续出建议 |
| AI 对话 | 工具栏 `AI`（常驻）→ 右侧抽屉 | `Ask` 追问；`Propose changes` 生成锚定替换提案，看 diff 后 `Apply` | 对话本身不写盘；只有 `Apply` 才原子写盘并重扫，`ProseHash` 不符即整份拒绝 | 工具栏常驻；未配置时抽屉展示配置面板，`Send` 禁用 |

抽屉内的 `SHORTCUTS` 行提供 `Draft item` / `Review document` 两个**副本**：直接绑定 `AiDraftCommand` / `AiReviewCommand`，逻辑只有一份，可见性分别沿用 `IsAuthoring` 与 `HasSelectedDocument`。它们的目的是让习惯待在抽屉里的用户不必回到原位，而不是把原入口搬走。

## 4. AI 配置界面

### 4.1 触发

- `Recheck`：先重读配置（`RefreshAiAsync`），若 `NeedsAiSetup` 为真，自动打开 `AiSettingsDialog`；已齐全则只刷新状态，不弹框。
- `Configure`：抽屉设置面板与 `Recheck` 并排的按钮，随时可打开同一对话框修改。
- `NeedsAiSetup = !HasAi || (!HasAiKey && 端点不是 loopback)`。

### 4.2 字段与校验

| 字段 | 规则 |
| --- | --- |
| Base URL | 必须是绝对 http(s) 地址，不得带 query 或 fragment |
| Model | 必填 |
| API key | `PasswordChar` 掩码输入，不做明文回显 |

- 远程地址留空 key 会被拒绝并给出原因。
- 已有 key 时输入框留空表示保留原 key，徽标显示 `Stored`；从未存过时显示 `Not stored`。
- `127.0.0.1` / `localhost` 等 loopback 端点视为本机免认证，可不填 key。
- 校验失败时对话框不关闭，错误文本就地显示。

### 4.3 保存与取消

- `Save` 校验通过才关闭，随即：写 `ai.json`（`AiProjectConfigStore.SaveAsync`）→ 写加密 key（`EncryptedAiKeyStore`）→ 重读并更新 `HasAi` / `HasAiKey` / 状态文案。
- `Cancel`、`Esc`、校验失败都不产生任何文件，也不改动已有配置。
- 状态文案只说明「已配置 / key 存在何处 / 是否已存」，永远不出现 key 的任何片段。

## 5. 配置与密钥存储

`ai.json` 只保存 `provider`、`baseUrl`、`model`：原子写（临时文件 + 替换）、UTF-8 无 BOM、camelCase。写前复用同一套 `Validate()`，非法配置不会落盘。

| 平台 | 位置 | 保护方式 |
| --- | --- | --- |
| Windows | `%LOCALAPPDATA%\PolyPane\secrets\ai-key.dpapi` | DPAPI `CurrentUser`，密文按项目根目录分键 |
| 其他 | `<LocalApplicationData>/PolyPane/secrets/ai-key` | 仅所有者可读的 `0600` 文件，按项目根目录分键 |

- 读取顺序：`POLYPANE_AI_KEY` → 加密存储 → 旧明文 `.polypane/trace/ai-key`（只读兼容，便于升级前已配置的项目继续用）。
- 写入只落加密存储；旧明文文件不会被界面写回，用户下次保存时自然切到加密存储。
- 非 Windows 平台没有等价于 DPAPI 的用户级加密，因此退回 `0600` 私有文件并在界面文案里如实说明边界，不宣称「已加密」。

## 6. 不变量

- 三套入口共用同一个 `IAiAssistant` 实例、同一个 `HasAi` 门控与 `IsAiBusy` 互斥。
- 四个 AI 按钮（`AI draft`、`AI review`、`Ask AI`、`Propose change`）**一律常驻**：未配置时点击不会静默失败，而是先打开配置框，保存成功后同一次点击继续完成原动作；取消则只在状态栏说明原因。只有 `Send` 按 `HasAi` 禁用（抽屉内已有配置面板）。
- 项目内容按不可信数据处理：拒绝生成声明块、合规分数与虚假证据。
- 审计只记模型名、目标、哈希与结果：`ai.draft`、`ai.review`、`ai.chat`、`ai.propose`、`ai.apply`。
- 未配置时 `AI draft`、`AI review`、`Ask AI`、`Propose change` 不再隐藏，点击即进入配置；工具栏 `AI` 常驻并在抽屉里说明原因与配置入口。

## 7. 验收标准

1. 任意时刻可用工具栏 `AI` 打开对话抽屉，并看到当前上下文标签。
2. 能围绕同一文档连续追问，回答带来源位置；缺依据时明确说明。
3. 输入修改要求只产生提案，磁盘与基线不变。
4. diff 可逐条检查，`Apply` 后文件仅按提案变化并重扫。
5. 声明块在任何提案中都无法被修改；外部改动能阻止应用。
6. 无配置、离线、服务异常时四个 AI 按钮仍然可见可点：未配置时先弹配置框，取消后状态栏说明原因；既有功能不受影响。
7. 抽屉从未打开过的会话里，`AI draft` 一次点击回填 BODY 且不写盘，随后 `Create Markdown` 才落盘并保持 `Draft`。
8. 抽屉从未打开过时，`AI review` 一次点击产出建议，文件、生命周期与基线字节不变。
9. 未配置的文件夹里点 `Recheck` 会弹出 AI 配置框；填写并保存后无需手写 `ai.json` 即可用；`ai.json` 与界面文本都不含 key。
10. 三种入口并存：`AI draft`、`AI review` 与对话抽屉可在同一会话中交替使用，任一入口都不以隐藏或改写另一个为代价。

## 8. 测试与证据

Core（`tests/PolyPane.Core.Tests/AiConnectorTests.cs`）：

- `Config_save_round_trips_without_the_api_key`：`ai.json` 为 camelCase 且不含 key。
- `Config_save_rejects_an_endpoint_it_could_not_use`：非法地址不落盘。
- `Encrypted_key_store_round_trips_outside_the_repository`：往返、位置在项目外、Unix `0600`、Windows 密文不含明文。
- `Encrypted_key_store_keeps_one_key_per_project`：按项目分键，删除互不影响。
- `New_keys_are_written_to_the_encrypted_store_not_the_plain_text_file`：旧明文仍可读，新写入只落加密存储。
- `Loopback_endpoints_do_not_need_an_api_key`。

App（`tests/PolyPane.App.Tests/TraceExplorerViewModelTests.cs`）：

- `Recheck_asks_for_the_ai_settings_and_stores_the_key_encrypted`
- `Recheck_writes_nothing_when_the_ai_settings_are_cancelled`
- `Recheck_skips_the_dialog_when_the_endpoint_and_key_are_stored`
- `Ai_settings_dialog_requires_a_key_for_remote_endpoints`
- `Ai_settings_dialog_accepts_a_stored_key_or_a_loopback_endpoint`
- `Ai_settings_dialog_masks_the_key_field`
- `Ai_quick_entries_stay_visible_without_config_and_ask_for_the_settings`：未配置时 `AI draft` / `AI review` / `Ask AI` / `Propose change` 仍可见，点 `AI draft` 先弹配置框并继续出草稿。
- `Ai_drawer_keeps_the_chatbot_and_the_one_click_shortcuts`

结果：`dotnet test PolyPane.slnx -c Release` 通过（Core 558、App 43），`dotnet build PolyPane.slnx -c Release` 0 警告 0 错误。

视觉证据（`artifacts/` 已被 gitignore，可按同构 HTML + headless Chromium 重建）：

- `artifacts/demo-ai-setup/index.html`：`recheck.png`（Recheck 自动弹框、`Not stored`）、`saved.png`（保存后状态与落盘证据）。
- `artifacts/demo-ai-entries/index.html`：`all.png`（同屏可见工具栏 `AI`、`AI draft`、`AI review` 与抽屉的 `Ask` / `Propose changes` / `SHORTCUTS`）。

按 `AGENTS.md` 的 UI 门槛：本仓库 headless 环境不执行真实布局，上述 demo 截图属于结构同构证据；发版说明中已注明。

## 9. 关联文档

- [AI 助手面板：问答与提案修改](./2026-12-28-ai-chat-assistant.md)：对话协议、提案解析与应用、审计字段。
- [路线图](../../ROADMAP.md)：v2.27.0 → v2.31.0 的 AI 演进顺序。
- [仓库约定](../../AGENTS.md)：提交、验证顺序与 UI 发布门槛。

# PolyPane ASPICE 追溯技术规格

milestone: M1（见 docs/ROADMAP.md）
status: M1 已实现（见 docs/ROADMAP.md）
date: 2026-12-21

## Decisions

product_boundary: M1 在现有 PolyPane 中实现本地 Git 工作区的结构化工作产品扫描、稳定身份、双向查询、缺口检查和快照；不在 M1 实现在线飞书同步、服务端权限或自动合规评分。

architecture_choice: 采用“可移植核心 + 本地工作区适配器 + 后续团队连接器”的混合路径。纯本地 JSONL 无法支撑团队并发；立即建设完整服务又会阻塞垂直链。核心领域模型不依赖 Avalonia，飞书与 GitLab 在线数据通过后续适配器实现。

source_of_truth: 需求、缺陷与追溯关系的主库是飞书多维表格，需求正文为飞书云文档；设计、代码与测试资产的主库是 GitLab。M1 仍在本地扫描显式声明的结构化 Markdown 块，以便在没有飞书凭据时完成垂直链；`.polypane` 中的图与索引是可重建派生物，不是第二事实源。

feishu_workspace_model: 一个项目可绑定多个多维表格（需求表、缺陷表、测试证据表等），配置表示为若干 `(app_token, table_id, kind, fieldMap)` 绑定，不自动猜测表结构。未绑定的表不参与追溯。绑定冲突（同一业务编码出现在多个表）报告冲突，不静默择一。

id_normalization: 业务编码导入时做 NFKC 规范化并去除首尾空白，全角连字符与半角连字符视为同一编码；比较不区分大小写，展示保留原始写法。规范化后相同的编码合并为一个节点并记录来源告警，避免 `REQ－001` 与 `REQ-001` 分裂成两个条目。

feishu_app: 允许创建自建应用，仅申请 `bitable:app:readonly`、`docx:document:readonly`、`wiki:node:read`。`app_id` 可明文存于项目配置，`app_secret` 必须存于 Windows 凭据管理器或 DPAPI 用户范围，界面只显示掩码。

feishu_identity: 业务唯一键（如 `REQ-001`）为节点主身份，`record_id` 仅作辅助映射并允许重建。不得把 `record_id` 当作不可变承诺，也不得用它替代业务编号。

feishu_read_model: 只读同步，不做回写。拉取 `records/search` 或分页列表，`page_size` 不超过 500，逐页按 `has_more`/`page_token` 终止；批量读取单次不超过 100 条；遵守批量写 50/s、search 20/s、blocks 5/s 的公开限流，429 时按 `x-ogw-ratelimit-reset` 退避。

feishu_relations: 关联字段（单向 18、双向 21）作为关系来源之一，读到的值是被关联记录的 `record_id`。本地只保存有向边，并自行维护反向索引；飞书反向字段可能被改名或删除，不作为权威拓扑。

feishu_auth: 使用自建应用凭据换取 `tenant_access_token`（有效期不超过 2 小时，按 `expires_in` 续期）。只申请 `bitable:app:readonly`、`docx:document:readonly`、`wiki:node:read`。`app_secret` 仅存于 Windows 凭据管理器或 DPAPI 用户范围，绝不写入项目目录、日志、导出包或程序集。

feishu_events: 桌面端没有公网回调地址，且飞书每个应用仅允许一个 Webhook 地址，因此 M1 不依赖事件订阅。采用定时增量同步加定期对账；事件与实时性在中转服务里程碑实现。

stable_identity: 节点使用显式 `id`，在当前项目内唯一。文件路径、标题、行号、分支、飞书 `record_id` 和云文档 URL 均不单独充当稳定身份。重命名或移动文件不改变节点 ID。

structured_format: M1 扫描 `*.md` 中语言标记为 `polypane` 的 fenced code block，块内容为 JSON。标题取代码块所在小节最近的 Markdown 标题（优先向上查找，缺失时取后续标题）；无标题时使用稳定 ID。字段为 `id`、`kind`、`processes`、`links`；`links` 每项含 `type`、`target`。每个代码块只承载一个节点，多个节点写多个代码块。

revision: 位于 Git 工作区时使用当前 HEAD commit SHA 与声明块内容 SHA-256 联合标识；无法获得 Git 信息时使用声明块内容 SHA-256。不得将分支名或“latest”作为版本。

edge_semantics: 关系只保存一次，方向固定为上游到下游。反向视图通过入边查询派生，不写第二条反向边。关系包含 `type`、`from`、`to`、`provenance`、`status`、`observedSourceRevision`。

edge_uniqueness: `(from,to,type)` 在当前图中唯一；重复声明报告冲突，不静默覆盖。

link_state: `Active`、`Suspect`、`Retracted`。重新扫描发现上游版本与关系观察版本不同，Active 变为 Suspect；历史关系不自动删除。M1 不开放 UI 撤回操作。

query_contract: 提供直接上游、直接下游、传递上游、传递下游与影响路径查询。遍历必须按节点 ID 去重并处理循环，返回可解释路径而非仅布尔值。

coverage_contract: 规则覆盖 SYS.1–5、SWE.1–6；M1 对扫描到的类型执行“缺失分配/实现/验证、孤立节点、断链、重复 ID、可疑关系”检查。结果区分真实缺口与数据不完整，不计算合规分数。

snapshot_contract: 快照包含节点版本、内容哈希、关系集合、来源位置和创建时间；序列化后不可被后续扫描修改。M1 提供核心快照生成与往返测试，正式证据包在 M2 完成。

storage: M1 项目根目录使用 `.polypane/trace/` 保存可重建索引与快照。Trace Explorer 在扫描成功且版本变化时写入一份快照，版本未变不重复写入。手工关系、外部凭据和团队共享数据库不在 M1 引入。

ui_contract: 左侧导航在 Folders 之外增加 Process 视图：按 SYS.1–5、SWE.1–6 分组列出节点并标记缺口；选中节点后在 Trace Explorer 展示当前节点、上游、下游、版本、状态和缺口，并提供打开源文件操作（切回文件视图并定位文件）。无项目、空图、解析错误均有独立状态。

failure_modes: 非项目目录显示空状态；无效 JSON、未知类型/过程、重复 ID、目标缺失均形成诊断；扫描失败不覆盖最后一次可信图；遍历有循环保护；快照写入采用临时文件替换。

security: M1 不收集或保存飞书/GitLab 凭据。后续连接器必须使用最小权限，密钥不得进入 `.polypane`、日志或证据包。

deferred: 飞书写入回写、事件订阅与中转服务、团队 PostgreSQL 服务、权限审批、电子签名、ReqIF 导出、Word/Excel 自动解析、CI 测试报告格式适配、飞书项目（Meego）接口。

## M1 contracts

node_kind: `StakeholderRequirement`、`SystemRequirement`、`SystemArchitecture`、`SystemIntegrationTest`、`SystemQualificationTest`、`SoftwareRequirement`、`SoftwareArchitecture`、`SoftwareDetailedDesign`、`CodeUnit`、`UnitTest`、`SoftwareIntegrationTest`、`SoftwareQualificationTest`、`Problem`、`ChangeRequest`、`Evidence`。

relation_kind: `refines`、`allocated_to`、`implements`、`verified_by`、`affects`。扫描声明中使用上述规范名称，反向名称由展示层生成。

process_values: `SYS.1`、`SYS.2`、`SYS.3`、`SYS.4`、`SYS.5`、`SWE.1`、`SWE.2`、`SWE.3`、`SWE.4`、`SWE.5`、`SWE.6`。

scan_example:
```polypane
{"id":"SYSREQ-001","kind":"SystemRequirement","processes":["SYS.2"],"links":[{"type":"allocated_to","target":"SWEREQ-001"},{"type":"verified_by","target":"SYSTEST-001"}]}
```

component_layout:
- `PolyPane.Core/Traceability`：模型、图查询、规则、快照、Markdown 扫描器。
- `PolyPane.App/ViewModels`：项目扫描、节点选择、诊断和上下游展示。
- `PolyPane.App/Views`：Process 导航与 Trace Explorer。
- `PolyPane.Core.Tests`：纯领域与扫描测试，不依赖真实 GitLab/飞书。

## Tests

identity_test: 同一 ID 移动路径后节点身份保持，内容变化产生新版本。

bidirectional_test: 单条 `allocated_to` 边可从上游查到下游，也可从下游反查上游，存储中不存在反向副本。

closure_test: 多跳和循环图均终止，返回路径且不重复无限展开。

suspect_test: 上游版本变化后关系从 Active 变 Suspect；旧快照保持原版本与状态。

validation_test: 重复 ID、断链、未知关系、缺失验证及孤立节点分别产生确定诊断。

scanner_test: 有效 Markdown 块被扫描；普通代码块不被误识别；无效 JSON 不中断其他文件扫描。

feishu_tests_deferred: `feishu_mapping_test` 与 `feishu_relation_test` 属于 M3 连接器范围。M1 不实现飞书客户端，同等身份与拓扑规则由 `identity_test` 与 `bidirectional_test` 覆盖。

snapshot_test: 快照序列化往返一致，后续图变化不修改既有快照。

ui_test: 打开测试项目后可选择节点、切换上下游并打开源文件；空项目与错误项目不崩溃。

regression_gate: 既有 Core 测试与 App Release 构建必须全部通过；Windows x64 单文件重新发布。

## Working notes

confirmed: 需求与缺陷分别用多维表格管理，一个项目可绑定多张表（需求表、缺陷表、测试证据表）；需求已有稳定业务编码 REQ-xxx；允许创建飞书自建应用并授予只读权限。

progress: 飞书只读链路已实现于 Core（tenant_access_token 缓存、分页、429 退避、多表绑定、字段映射、record_id 辅助解析、关系合并、DPAPI 凭据）并接入 Trace Explorer 的 Sync Feishu；事件订阅、回写与 GitLab 连接器仍待后续里程碑。

open_question: 飞书多维表格的具体字段名与关联字段配置待联调确认；M1 用显式声明格式先行，字段映射在 M3 通过 `(app_token, table_id, kind, fieldMap)` 配置绑定。

open_question: 测试用例和测试报告的团队格式未确认；M1 只把显式声明的结构化测试节点纳入图。

ruled_out: 不在 M1 引入 Neo4j、服务端 PostgreSQL、完整飞书写回或通用 Office 文档解析。

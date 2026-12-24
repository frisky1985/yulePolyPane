# PolyPane 行业对标与专家评审（v1.7 起路线图）

日期：2026-12-24　基线：v1.6.0（`0e8191e`）
结论：v1.7 = 基线间差异 + 操作留痕；v1.8 起按 ReqIF、规则裁剪、评审记录、搜索与效率、测试覆盖、变体、团队化依次推进。

## 1. 目的与边界

以 Polarion ALM、IBM DOORS Next、Jama Connect、codebeamer、ReqView、StrictDoc 为参照，盘点 PolyPane 作为 ASPICE 追溯工具的能力缺口。评审只决定优先级，不改变产品约束：

- 不引入合规分数、不判定"通过/不通过"、不做电子签名。
- 事实源仍是项目目录内的 Markdown；所有导出均为派生件，不回写。
- 身份、关系与版本语义沿用 M1 契约，v1.7 不做扩展。

## 2. 现状（v1.6.0 代码事实）

| 能力 | 现状 | 位置 |
| --- | --- | --- |
| 条目/关系/修订 | Markdown 声明 → 稳定 ID、双向关系、修订 | `TraceGraphBuilder`、`TraceModel` |
| 过程规则 | SYS.1–5、SWE.1–6 固定规则与诊断 | `TraceRules`、`TraceAssurance` |
| 追溯矩阵 | 条目 × 11 过程，自持/覆盖/来源/缺口/可疑 | `TraceMatrix` |
| 影响分析 | 基线 vs 当前：Changed/Added/Removed 占位、下游闭包、Suspect 路径、图叠加与附件 | `TraceImpact*` |
| 基线 | 不可变 JSON、内容哈希、图摘要、链式前序哈希、`LoadAllAsync` | `TraceBaseline` |
| 评审包 | HTML/PDF/DOCX/XLSX、证据包 manifest | `TraceReviewExport`、`TraceEvidencePackage` |
| 文档管理 | SUP.7/SUP.8 状态、未批准门禁、Git 锚定校验 | `TraceDocuments`、`TraceGitVerification` |
| 导入/编辑 | Word/Excel 导入 + 校对清单；Source 模式就地编辑 | `TraceWordImport`、`TraceExcelImport`、`TraceMarkdownDraft` |
| 外部连接 | 飞书多维表格只读导入 | `Feishu/*` |
| 缺口 | 无基线对基线差异；无操作留痕/审计视图；无 ReqIF、规则裁剪、评审会话、全局搜索 | — |

## 3. 对标能力矩阵

| 能力 | 标杆普遍具备 | PolyPane v1.6 | 判断 |
| --- | --- | --- | --- |
| 需求条目与属性 | 是 | 是 | 无缺口 |
| 双向追溯与矩阵 | 是 | 是 | 无缺口 |
| 影响分析（基线→当前） | 是 | 是 | 无缺口 |
| 基线与不可变快照 | 是 | 是（哈希链） | 无缺口 |
| 基线→基线差异 | 是 | 否 | 高 |
| 评审会话/结论 | 是（签署除外） | 否 | 中 |
| 审计留痕 | 是 | 否 | 高 |
| ReqIF 导入/导出 | 是 | 否 | 中 |
| 规则/过程裁剪 | 是 | 否 | 中 |
| 测试用例与结果 | 是 | 仅 `verified_by` | 中高（涉及身份模型） |
| 变体/复用/分支 | 是 | 否 | 中（风险最高） |
| 团队协作/权限 | 是 | 否 | 高成本，沿 M3/M4 门禁 |
| 全局搜索/命令面板 | 是 | 仅表格过滤 | 中低 |
| 大项目性能 | 是 | 全量扫描 | 中 |

## 4. 专家评审

评审角色：ASPICE 主任评估师、需求与配置经理、工具架构师。评分 1–5，D 为"低风险得高分"。

| 编号 | 建议 | 审计 | ASPICE | 频次 | 风险 | 依赖 | 合计 | 排期 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| N1 | 基线间差异 + 差异附件 | 5 | 5 | 4 | 4 | 4 | 22 | v1.7 |
| N2 | 操作留痕与哈希审计链 + 审计视图 | 5 | 4 | 3 | 4 | 4 | 20 | v1.7 |
| N3 | ReqIF 1.2 导出 | 4 | 3 | 3 | 4 | 3 | 17 | v1.8 |
| N4 | 项目级规则裁剪与严重度覆盖 | 3 | 5 | 3 | 3 | 3 | 17 | v1.8 |
| N5 | 评审会话与结论记录（无签署） | 4 | 4 | 3 | 3 | 2 | 16 | v1.9 |
| N7 | 全局搜索 + 命令面板 | 1 | 1 | 5 | 4 | 4 | 15 | v1.9 |
| N6 | 增量扫描与缓存 | 1 | 1 | 4 | 3 | 4 | 13 | v1.9 |
| N8 | 测试用例与结果覆盖 | 4 | 5 | 2 | 1 | 2 | 14 | v2.0 |
| N10 | 大图/宽表性能 | 2 | 1 | 4 | 2 | 3 | 12 | v2.0 |
| N9 | 变体/复用 | 3 | 4 | 2 | 1 | 1 | 11 | v2.0 |

意见摘要：

- 评估师：N1/N2 回答"两次冻结之间改了什么、谁在何时做了什么"；没有签署能力前 N5 价值有限。
- 需求经理：N1 是评审会最高频诉求；N3 是与外部交换的现实入口，但需先稳定属性映射，故排 v1.8。
- 架构师：N8/N9 触碰身份与版本语义，单独立项评审；N6/N7 是体验优化，不挤占审计能力。

**决定**：v1.7 先交付 N1 + N2；其余按上表次序推进。

## 5. 路线图

| 版本 | 主题 | 内容 | 发布门槛 |
| --- | --- | --- | --- |
| v1.7 | 审计与差异 | 基线间差异（界面 + HTML/PDF 附件）、操作留痕与审计链、审计视图 | 测试全绿、0 警告、截图验收 |
| v1.8 | 交换与裁剪 | ReqIF 1.2 导出（映射可查看）、项目级规则裁剪与严重度覆盖 | 同上 + ReqIF 自校验 |
| v1.9 | 评审与效率 | 评审会话记录、保存视图、全局搜索、命令面板、增量扫描缓存 | 同上 + 1 万条目基准 |
| v2.0 | 覆盖与规模 | 表格/矩阵虚拟化与索引、测试用例与结果覆盖（N9 变体另立设计稿） | 身份模型扩展评审通过 |
| v2.x | 团队化 | M3 飞书/GitLab 连接器 → M4 服务端/权限/跨项目审计 | 单机流程经真实项目验证 |

## 6. v1.7 交付内容

### 6.1 基线间差异

`TraceBaselineDiff.cs`：

- `TraceDiffState`（Unchanged/Added/Removed/Changed）与节点、关系、文档三类差异记录。
- 节点按 `TraceIdentity` 匹配，修订不同即 Changed；关系按 from/type/to 匹配；文档按相对路径与 SHA-256 匹配。
- 输入必须通过 `TraceBaselineHasher.Verify`，任一侧被篡改即拒绝。
- 输出双侧 ID、内容哈希、图摘要、冻结时间、源修订与计数摘要。

`TraceBaselineDiffExport.cs` / `TraceBaselineDiffPdf.cs`：写入 `exports/diff/diff-<from>-to-<to>-<time>/`，含 `diff.html`、`diff.pdf`、`manifest.json`；manifest 记录双侧哈希与每个文件的 SHA-256。

界面：BASELINE 卡片新增 `Compare baselines`；`BASELINE DIFF` 卡片提供 FROM/TO 选择、差异列表（added/changed/removed 着色）、`Export diff`、`Locate`、`Close`。默认选中最新基线与它的前序基线。

### 6.2 操作留痕

`TraceAuditLog.cs`：

- `.polypane/trace/audit.jsonl` 追加写；每条含序号、时间、动作、目标、细节、操作者、前序哈希与自身哈希。
- 哈希链：`SHA-256(序号\n时间\n动作\n目标\n细节\n操作者\n前序哈希)`；首条前序哈希为空。
- `VerifyAsync` 检查 JSON、序号连续、前序衔接与哈希重算，返回首个问题序号。
- 操作者取操作系统用户名；本地单用户留痕，不构成身份认证或电子签名。
- 日志不参与基线哈希，写入失败只提示一次、不阻断主操作。

接线的动作：`baseline.freeze`、`review.export`、`impact.compare`、`impact.export`、`diff.export`、`document.save`。

界面：`ACTIVITY` 卡片显示最近 8 条与链校验状态（`chain verified · n entries` / `chain broken at #n`），`Open log` 在文件视图中定位日志。

## 7. 验证与边界

- 单测：差异计数/排序/文档哈希/篡改拒绝；差异附件文件与 manifest；审计追加顺序、链校验、篡改与删行、并发追加。
- 全量 `dotnet test PolyPane.slnx -c Release` 与 `dotnet build PolyPane.slnx -c Release` 0 警告。
- 虚拟显示验收：连续两次冻结后比较、导出，核对 manifest 哈希与界面计数；审计卡片显示冻结/导出记录。
- 已知边界：审计链只能发现"写后篡改/删行"，无法防御有写权限者的整体重写；基线数量多时比较会全量读取，性能优化归入 v1.9。

## 8. v1.8 交付内容

### 8.1 ReqIF 1.2 导出

`TraceReqifExport.cs`：

- 输入必须是校验通过的冻结基线；任何哈希不符直接拒绝，不产生导出目录。
- 输出写入 `exports/reqif/reqif-<基线 ID>-<时间>/`，含 `trace.reqif`、`reqif-mapping.csv`、`manifest.json`。
- `trace.reqif`：`REQ-IF` 1.2 命名空间；`REQ-IF-HEADER` 记录创建时间、工具 `PolyPane`、版本 `1.2` 与标题；每种条目 kind 一个 `SPEC-OBJECT-TYPE`（含 Title/Kind/Processes/Revision/Owner/Status/Verification 与项目自定义属性定义），SPEC.1–5/SWE.1–6 关系 kind 一个 `SPEC-RELATION-TYPE`；每个条目一个 `SPEC-OBJECT`（`SO-<条目 ID>`，`LONG-NAME` = 标题，属性值含声明属性与自定义属性）；每条关系一个 `SPEC-RELATION`（SOURCE/TARGET 指向 spec object）；另含平铺 `SPECIFICATION` 便于外部工具导入。
- 标识符规则：替换非 ASCII 字母/数字/-/_/. 字符，首字符非字母时加下划线；冲突加 `-2` 序号，保证 xsd:ID 唯一。
- `reqif-mapping.csv`：`kind,item_id,spec_object_id,title`，按条目 ID 排序，含逗号/引号转义，用于核对"条目 ↔ SpecObject"映射。
- `manifest.json`：基线 ID 与内容哈希、源修订、冻结/导出时间、工具与版本、条目/关系计数、被跳过的关系数（指向基线外条目的悬空关系）、文件大小与 SHA-256、`selfVerified`。
- 自校验：写盘后用 `XDocument` 回读，核对版本、SpecObject 数量、ID 唯一性、每个映射目标存在、标题一致、关系数量与端点存在且属于本次导出、SpecHierarchy 数量；任一不符抛 `InvalidDataException` 并清理临时目录。

界面：REVIEW EXPORTS 下的 `REQIF 1.2` 段提供 `Export ReqIF`、`Locate ReqIF`，显示条目/关系计数、自检结果、跳过数与包路径；导出写入 `reqif.export` 审计动作。

### 8.2 项目级规则裁剪

`TraceRuleTailoring.cs`：

- `TraceRuleCatalog` 列出 10 个可裁剪规则（悬空目标、孤立条目、缺少分配/实现/验证/细化/影响、缺少上游、意外过程、可疑关系），带显示名、说明与内置严重度。
- `TraceRuleConfiguration`：`enabled` 关闭规则后其发现不再产生；`severity` 覆盖内置严重度（Info/Warning/Error）。配置只接受规则代码；未知代码、未知设置或非法严重度抛出 `InvalidDataException`，界面提示后按内置规则运行，不静默改写配置。
- `TraceRuleConfigurationStore` 读写 `.polypane/trace/config.json`（`{"rules":{"MissingVerification":{"enabled":true,"severity":"Error"}}}`）；无覆盖时删除文件；原子写。
- `TraceGraph` 构造时应用配置：禁用规则的发现不进入 `Diagnostics`，覆盖后的严重度进入过程评估、界面计数、评审导出与冻结门禁（警告被提升为错误时会阻止冻结）。
- 应用顺序：扫描 → 重建/迁移关系 → 评审决策 → 规则裁剪；裁剪基于未裁剪图重复应用，保证多次切换不累积。

界面：RULES 卡片列出每条规则的启用开关与严重度选择（Default/Info/Warning/Error），显示 `n/10 active · m override(s)` 与配置文件状态，`Reset rules` 恢复内置规则并删除覆盖文件。

### 8.3 验证与边界

- 单测：规则开关（仅移除对应发现、保留结构诊断）、严重度覆盖（发现与过程状态转为 Blocked）、配置往返与删除、未知代码/非法严重度/未知设置/损坏文件的拒绝；ReqIF 计数/ID/属性/关系/映射/manifest 哈希/重复导出编号/篡改拒绝/标识符清洗与 CSV 转义。
- 全量 `dotnet test PolyPane.slnx -c Release` 221 项全绿，`dotnet build PolyPane.slnx -c Release` 0 警告。
- 虚拟显示验收：演示项目冻结后导出 ReqIF 并核对界面与磁盘 manifest（12 条目 / 12 关系 / 自检通过）；关闭孤立条目规则、将缺少验证提升为 Error，确认配置写盘、重启后加载与 `Reset rules` 删除覆盖（截图见 `artifacts/v1.8/`）。
- 已知边界：ReqIF 仅导出，不做导入；不写 ReqIF 扩展与关系组；规则裁剪写入基线时只体现评估结果，不在基线内单独记录开关（差异比较仍按评估计数）；悬空关系在 ReqIF 中跳过并在 manifest 计数。

## 9. EA 调研与 v1.9 设计输入（2026-12-24）

Enterprise Architect 并非原生 ASPICE 工具，其价值在通用需求/追溯/基线/评审/审计平台与生态（MDG、LemonTree）。可迁移结论：

- 直接吸收（不动 M1）：Review 元素模型 → v1.9 评审会话；Model Search 保存查询 → v1.9 保存视图；矩阵内编辑链接 → v1.9 之后的效率项。
- 需身份/版本语义评审（v2.0）：Time Aware 的"克隆为新版本 + 保留追溯" → 轻量变体；元素级测试记录 → 测试用例与结果覆盖。
- 不迁移：UML/SysML/AUTOSAR 建模与 XMI、共享仓库与权限（v2.x 另行评估）、Baseline Revert 与 LemonTree 三方自动合并（与不可变基线、Markdown 事实源冲突，最多提供基线文本查看）。

设计稿：`docs/staging/specs/2026-12-24-v1.9-review-and-saved-views.md`，含评审会话与保存视图的数据模型、存储与完整性、审计动作、界面、评审包附页、测试与里程碑。

## 10. v1.9 交付内容

### 10.1 评审会话与评审包

- `TraceReview*` 提供基线锚定的评审会话、范围校验、评论与结论；关闭时写入 `ClosedContentHash`，加载时重算校验，关闭后只读。打开、评论和关闭分别写入 `review.session.open`、`review.session.comment`、`review.session.close` 审计动作。
- REVIEWS 卡片支持创建、定位条目、追加评论、选择结论和关闭会话；操作者沿用操作系统用户名，不构成认证、签署或合规判定。
- HTML/PDF 评审包新增 Reviews 附页，仅纳入当前基线上已关闭的会话；manifest 记录评审源文件 SHA-256。Xvfb 验收已核对评论、结论、关闭只读状态、附页内容及 manifest 哈希一致性。

### 10.2 保存视图、全局搜索与命令面板

- `TraceSavedView` 将名称与现有 `Search / Kind / Process / Column / Descending` 表格查询保存到 `.polypane/trace/views.json`；重名、未知字段、非法枚举和非法过程拒绝加载，保存采用原子写。
- `Ctrl+K` 在主窗口统一打开命令面板，支持现有命令、保存视图、条目定位与 `search <text>`；Enter 执行、Up/Down 选择（选中项高亮并自动滚入可视区）、Esc 关闭。条目定位与表格搜索沿用既有过滤和选择管线，属性值搜索通过同一条表格查询完成。
- 评审评论引用的条目若已不在当前图中，保留原 ID 并标注 `missing in baseline`，不再提供定位按钮，也不阻断会话查看。
- Xvfb 验收已覆盖 `SYSR` 过滤、方向键与 Enter 定位 `SYSR-001`、Esc 关闭，以及保存视图的保存、过滤恢复和删除。

### 10.3 增量扫描与验证

- `.polypane/trace/scan-cache.json` 按相对路径与规范化文本 SHA-256 复用 Markdown 解析产物；变更文件重新解析，删除文件移出缓存。缓存损坏自动全量重建，写失败不阻断扫描，缓存不进入基线哈希。
- 缓存一致性基准覆盖 100 个文件、共 1 万条目；演示项目二次扫描后 12 个条目的 revision 保持一致，缓存仅包含 4 个 Markdown 源文件。
- 全量 `dotnet test PolyPane.slnx -c Release` 241 项全绿，`dotnet build PolyPane.slnx -c Release` 0 警告、0 错误；应用版本更新为 1.9.0。
- Xvfb 截图见 `artifacts/v1.9/`：`command-palette.png`、`review-closed.png`、`saved-view.png`、`trace-explorer.png`。

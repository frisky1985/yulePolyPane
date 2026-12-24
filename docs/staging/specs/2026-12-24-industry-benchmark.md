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
| v1.9 | 评审与效率 | 评审会话记录、全局搜索、命令面板、增量扫描缓存 | 同上 + 1 万条目基准 |
| v2.0 | 覆盖与规模 | 测试用例/结果覆盖、变体与复用、大图宽表虚拟化 | 身份模型扩展评审通过 |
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

# PolyPane ASPICE 追溯路线图

- [x] M1: 本地 Git 结构化工作产品 → 稳定节点/关系 → 双向查询/缺口检查 → PolyPane Trace Explorer，形成一条可运行的 SYS.2 → SWE.1 → SWE.2/3 → SWE.4 垂直链。
- [x] M2: 完整执行 SYS.1–5、SWE.1–6 关系规则，完成不可变基线、影响确认和评估证据包。
- [x] M2 扩展: SUP.7 文档管理与 SUP.8 配置管理 MVP——文档生命周期、未批准门禁、基线文档摘要、配置项统计与变更分析、证据包文档清单。
- [x] M2 扩展: Git 锚定基线校验——从 commit 重建源输入、源摘要比对、差异明细与评估漂移提示。
- [x] M2 扩展: Word/Excel 导入闭环——`.docx`/`.xlsx` 单向转换、显式编号与表头映射、日期格式化、校对清单（界面预览 + 导入旁写清单）、复用写盘防护（v1.4.0）。
- [x] M2 扩展: 追溯矩阵——条目 × SYS.1–5/SWE.1–6 的关系、缺口与可疑，界面矩阵（列冻结/横向滚动/仅问题行）与评审导出矩阵页及 XLSX `Matrix` 工作表（B，v1.5.0）。
- [x] M2 扩展: 变更影响可视化——链路图叠加基线/当前状态（Changed/Added/Removed 占位与下游闭包）、Impact 列表联动、独立 HTML/PDF 影响附件（含基线标识与哈希）（C，v1.6.0）。
- [x] M2 扩展: 文档就地编辑——DOCUMENT 面板 Source 模式可编辑，脏标记、保存/重载、原子写、BOM 与换行保留、外部改动冲突检测，保存后自动重扫（v1.6.0）。
- [x] M2 扩展: 基线间差异与操作留痕——两次冻结之间的条目/关系/文档差异（界面 + HTML/PDF 附件，记录双侧哈希）；`.polypane/trace/audit.jsonl` 哈希链留痕与 ACTIVITY 视图（v1.7.0，见 `docs/staging/specs/2026-12-24-industry-benchmark.md`）。
- [x] M2 扩展: 交换与裁剪——ReqIF 1.2 导出（条目/属性/关系、ID 映射 CSV、manifest 哈希与回读自校验）；项目级规则裁剪与严重度覆盖（`.polypane/trace/config.json`、RULES 卡片、恢复默认）（v1.8.0，见同文档第 8 节）。
- [x] M2 扩展: 评审与效率——基线锚定评审会话、评论与结论、关闭完整性哈希、评审包 Reviews 附页；保存视图、全局搜索与命令面板；Markdown 增量扫描缓存（v1.9.0，见同文档第 10 节）。
- [x] M2 扩展: 覆盖与规模——表格行复用与 `ListBox` 虚拟化、矩阵窗口化与链路图阈值收窄、评审索引与基线头部读取、测试结果属性与覆盖清单（COVERAGE 卡片、覆盖 CSV、评审包 Coverage 页与 XLSX 工作表）（v2.0.0，见 `docs/staging/specs/2026-12-24-v2.0-performance-and-test-coverage.md`）。
- [x] M2 扩展: 需求链路视图——`TraceChain` 沿既有五类边算传递闭包，SELECTED ITEM 内 `CHAIN` 卡片按阶段平铺需求→设计→代码→测试并列出既有缺口诊断作断点；评审包 `Trace chains` 页、XLSX `Chains` 工作表与 manifest 计数；不改身份、关系与判定（v2.1.0，见 `docs/staging/specs/2026-12-24-v2.1-requirement-chain-view.md`）。
- [x] M3 扩展: 飞书多维表格只读同步闭环——记录级哈希快照增量（`.polypane/trace/feishu-state.json`，绑定签名入指纹）、三类对账与 `feishu-recon.json`（远程有本地无 / 本地有远程无 / 字段漂移）、`feishu.sync` 与 `feishu.reconcile` 审计、跨平台密钥（DPAPI → `POLYPANE_FEISHU_SECRET` → `0600` 密钥文件）、属性映射（`owner/status/verification/result` 进入覆盖统计）、界面 `FEISHU` 卡片（配置状态、上次同步摘要、差异清单、`Reconcile`）（v2.2.0，见 `docs/staging/specs/2026-12-24-m3.1-feishu-connector.md`）。
- [x] M3 扩展: 飞书云文档只读读取——`feishu.json` 增加 `documents[]` 绑定；docx 元信息与块分页读取（数字 `block_type` + 未知兜底 + 无父块兜底），按 `children` 深度优先展平成「类型 + 层级 + 文本」并生成正文 SHA256；派生缓存 `.polypane/trace/feishu-docs.json`（含预览，可删）；正文 `[[ID]]` 解析为既有内联引用并在同步时进图（复用 `UnknownInlineReference`）；证据包新增 `feishu-documents.json`（只存 token/标题/revision/哈希/块数）；界面 FEISHU 卡片 DOCS 小节（读取三态、行列表、只读预览）；审计 `feishu.docs`（v2.2.0，见 `docs/staging/specs/2026-12-24-m3.2-feishu-docx.md`）。
- [x] M3 扩展: GitLab 只读连接器——`gitlab.json`（`baseUrl`/`project`/`idLabelPrefix`/`kinds`/`attributeLabels`/`links`/MR 与提交开关）；Issue 标签作业务编码与类型、标签前缀映射属性；`updated_after` 增量 + 整份快照重建（`.polypane/trace/gitlab-state.json`）；Issue links → 既有五类关系（声明优先、类型推断兜底、不支持类型产诊断）；已合并 MR（可选提交）→ `CodeUnit` 与 `Implements`；三类对账与 `gitlab-recon.json`；证据包 `gitlab.json`（MR 号/提交 SHA/合并时间/流水线状态）；`gitlab.sync` 与 `gitlab.reconcile` 审计；`POLYPANE_GITLAB_TOKEN` 或 `0600` token 文件；界面 `GITLAB` 卡片（v2.2.0，见 `docs/staging/specs/2026-12-24-m3.3-gitlab.md`）。
- [x] M2 扩展: 过程保障视图——`Coverage` 模式把“需求 × 验证用例”做成可编辑矩阵（行按 SYS/SWE 过程排序、列按用例层级、状态列 Verified/Suspect/No test/Inspection/Retracted），右侧关系详情与一致性说明，聚焦链路按阶段平铺；矩阵单元格可直接 Link/Unlink `verified_by`（`Edit links` 开关，写回 Markdown 的 `polypane` 块）；每次编辑保存编辑前后全文快照到 `.polypane/trace/link-edits.json`（最多 20 条），支持一键回滚与历史列表逐条回滚（仅同文件最新一条可回滚，`trace.link`/`trace.unlink`/`trace.undo` 审计）；飞书/GitLab 卡片对超过 24 小时的快照标注 `Stale`（v2.3.0，见 `docs/staging/specs/2026-12-25-assurance-coverage.md`）。
- [x] M2 扩展: 批量编辑与多选回滚——`Multi-select` 打开后按行勾选，rail `BATCH` 面板选目标用例层级后 `Link all`/`Unlink all`（只处理状态符合动作的格子，幂等，每条仍单独落快照与审计，最后只重扫一次）；历史列表勾选后 `Undo selected` 批量回滚，逐条走同一套文本比对规则，部分失败如实报告（v2.4.0，见同文档第 6 节）。
- [x] M3 扩展: 事件中转最小可用版——`PolyPane.Relay` 用 `HttpListener` 监听 `localhost:5280`，提供 `GET /health`、`POST /feishu/events`、`POST /gitlab/events`；飞书按 `SHA256(timestamp+nonce+encryptKey+body)` 验签并回 `url_verification` challenge，GitLab 校验 `X-Gitlab-Token`；事件按 Id 去重后写入 `.polypane/trace/relay-events.json`（最多 200 条，可删）；桌面端按来源计数并在同步成功后清空；协议规则与 HTTP 解耦，可无端口单测（v2.4.0，见 `docs/staging/specs/2026-12-25-event-relay.md`）。
- [x] M3 扩展: 中转收口——飞书 `encrypt` 载荷解密（AES-256-CBC，密钥为 encryptKey 的 SHA256、前 16 字节为 IV、PKCS7 填充；顺序固定为先验签再解密，解密后与明文事件同走一条分支，失败 400 且不落盘）与 systemd 用户单元常驻部署（`deploy/polypane-relay.service`，凭据走 `EnvironmentFile`）（v2.5.0，见 `docs/staging/specs/2026-12-25-event-relay.md`）。
- [x] M3: 接入飞书多维表格/云文档与 GitLab 连接器，实现增量同步、限流退避与定期对账；实时事件由中转服务承担。（M3.1 多维表格同步、M3.2 云文档读取、M3.3 GitLab 连接器、事件中转、飞书加密载荷解密与 systemd 常驻部署已完成，v2.5.0 收口）
- [x] M4 扩展: 团队服务与 PostgreSQL——`PolyPane.Server` 最小 API（`/health`、`/api/projects`、`/api/projects/{id}`、`POST /api/projects/{id}/snapshots`），共享令牌鉴权、路由 id 与体积 id 一致性校验、快照版本门禁；PostgreSQL `team_projects` 单表 upsert（`counts`/`snapshot` 存 jsonb）与内存实现；桌面端 `TEAM` 卡片（服务器地址、会话内最后推送摘要、`Push snapshot`）与 `team.push` 审计；快照只搬运桌面已算好的数字，不在服务端重算覆盖率（v2.6.0，见 `docs/staging/specs/2026-12-25-team-service.md`）。
- [x] M4 扩展: 角色权限与审批流——`X-PolyPane-Role` 三种角色（viewer 只读、reviewer/admin 可推送与审批），共享令牌之上的 `POST /api/approvals`、`/decide`、`/withdraw` 与按项目/状态过滤的列表；`ApprovalWorkflow` 状态机（Draft→Pending→Approved/Rejected/Withdrawn）含四眼规则（提交人不能批自己的请求），决策用状态 CAS 防止双批；桌面端 TEAM 卡片 `APPROVALS` 区域（计数、提交、批准/驳回/撤回）与 `approval.*` 审计；`POLYPANE_TEAM_APPROVALS=required` 时冻结基线与 ReqIF 导出按项目/动作/修订校验审批，服务不可达即失败关闭（v2.7.0，见 `docs/staging/specs/2026-12-25-roles-and-approvals.md`）。
- [ ] M4: 团队服务、PostgreSQL、权限审批、组织级模板与跨项目审计。

约束：完整 SYS/SWE 的身份、关系和版本语义从 M1 建立；里程碑只划分交付闭环，不允许后续通过重写身份模型补全范围。

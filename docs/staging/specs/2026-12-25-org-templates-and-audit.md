# PolyPane 组织级模板与跨项目审计设计稿（M4.3）

日期：2026-12-25　基线：v2.7.0（`e7693f5`）
状态：已实现，随 v2.8.0 交付
来源：`docs/ROADMAP.md` M4“团队服务、PostgreSQL、权限审批、组织级模板与跨项目审计”。v2.7.0 之后，团队视图有了角色与审批，但每个项目仍各自裁剪规则，团队也看不到“跨项目到底发生了什么”。
本稿覆盖：组织模板（规则预设与文档清单）、跨项目审计（上传、聚合、导出）、协议与存储、桌面端卡片与边界。

## 1. 目标与边界

目标：让组织用一个预设统一项目规则与文档期望，并让审计离开单机目录——把各项目的审计行上传到团队服务，按动作与项目聚合后导出。

明确不做（本版）：

- 模板不从服务端下发：内置预设写在代码里，团队要新增预设需要发版；没有模板编辑界面；
- 模板不创建文档，只做清单核对；没有文档内容模板（章节骨架）与自动补全；
- 不合并本地审计链：上传的是审计行，服务端不复算哈希链，校验仍以各项目的 `audit.jsonl` 为准；
- 不做保留策略与清理：审计行按主键去重后长期保留，没有过期删除；
- 审计导出不含明细的哈希与链校验结果，只是可读报告。

## 2. 组织模板

`src/PolyPane.Core/Team/OrganizationTemplates.cs`：

| 类型 | 说明 |
| --- | --- |
| `TemplateRulePreset` | 规则代码 + 是否启用 + 可选严重度 |
| `TemplateDocument` | 期望文档的文件名、标题与 ASPICE 过程 |
| `OrganizationTemplate` | 预设本身；`ToRuleConfiguration()` 把预设转成项目规则配置 |
| `TemplateDocumentStatus` | 单个文档在项目里是否存在 |
| `OrganizationTemplateCatalog` | 三个内置预设、按 id 查找、文档核对 |

内置预设：

| id | 名称 | 规则 | 文档 |
| --- | --- | --- | --- |
| `aspice-baseline` | ASPICE baseline | 不覆盖，内置规则全集 | 七份过程文档（SYS.1–SWE.6） |
| `aspice-strict` | ASPICE strict | 测试结果与可疑关系升为 Error，过程归属升为 Warning | 七份过程文档 |
| `lightweight-review` | Lightweight review | 过程归属与缺失影响降为 Info，测试结果规则关闭 | 三份评审最小集 |

- 应用模板 = 用预设**替换**项目现有裁剪，写入 `.polypane/trace/config.json`（无覆盖时删除文件），随后重建 RULES 卡片并重新应用规则；
- 未知规则代码在 `ToRuleConfiguration()` 抛出 `InvalidDataException`，不会写出半份配置；
- 文档核对按文件名（大小写不敏感）比较，结果只用于显示 `present`/`missing`，不写盘。

## 3. 跨项目审计

`src/PolyPane.Core/Team/AuditAggregation.cs`：

| 类型 | 说明 |
| --- | --- |
| `TeamAuditRecord` | 项目、动作、时间、操作者、目标、明细 |
| `TeamAuditUpload` | 一次上传的行集合；上限 `TeamAuditLimits.MaxUpload = 2000` |
| `AuditBucket` / `TeamAuditSummary` | 按动作、按项目的计数与最近时间，可带时间窗 |
| `TeamAuditQueryResult` | `GET /api/audit` 的响应：摘要 + 明细 |
| `TeamAuditReport` | Markdown 与自包含 HTML 渲染 |

规则：

- 上传按 `(project, at, action, target)` 去重，重复上传返回新增 0 行，桌面可以反复推送最新 200 行而不产生噪声；
- 摘要按“动作”“项目”分组，计数降序、键名升序，`latestAt` 取窗口内最大值；时间窗由查询的 `since` 决定；
- Markdown 转义表格竖线与换行，HTML 用 `WebUtility.HtmlEncode` 转义所有外部值；导出只包含最新 200 行明细。

## 4. 协议与存储

| 路由 | 方法 | 行为 |
| --- | --- | --- |
| `/api/projects/{id}/audit` | POST | 角色至少 `reviewer`；体为 `{"entries":[...]}`；返回 `{"projectId":...,"accepted":n}` |
| `/api/audit` | GET | 支持 `projectId`、`action`、`since`、`max`；返回摘要与明细，非法时间戳 400 |

- 两条路由都先过共享令牌（401），上传再判角色（403，viewer 只读）；
- PostgreSQL 表 `team_audit`：主键 `(project_id, at, action, target)`，插入用 `ON CONFLICT DO NOTHING`，查询按 `at DESC` 并 `LIMIT`；
- 未配置 `POLYPANE_TEAM_DATABASE` 时用 `InMemoryAuditStore`，重启即清空。

## 5. 桌面端

- 右栏新增 `TEMPLATES` 卡片：预设下拉、说明、`present/missing` 文档清单与 `Apply rules`；应用后状态栏与 ACTIVITY 记录 `template.apply`；
- 右栏新增 `AUDIT` 卡片：`Push`（读本地最近 200 行上传）、`Refresh`（读最近 30 天跨项目聚合，列出前 8 个动作）、`Export`（写 `.polypane/team/audit-report.md` 与 `audit-report.html`）与 `Open folder`；
- 上传成功追加本地审计 `team.audit`（目标为项目 id），导出追加 `diff.export`（目标 `audit-report`），沿用既有动作名，不新增导出专用动作；
- 视图角色为 `viewer` 时 `Push` 直接给出提示，不会发起请求（服务端仍会再判一次）。

## 6. 验收

| 项 | 判据 |
| --- | --- |
| 模板目录 | id 唯一；baseline 无覆盖且 7 份文档；strict/light 的严重度与开关符合预设 |
| 模板应用 | 预设转配置后 `EffectiveSeverity`/`IsEnabled` 正确；未知规则代码抛 `InvalidDataException` |
| 文档核对 | 文件名大小写不敏感，缺失项标记 `missing` |
| 摘要 | 时间窗过滤、总数、项目数、`latestAt`、动作/项目计数与排序正确；空集合无 `latestAt` |
| 报告 | Markdown 转义 `|`；HTML 转义标签且保留原文内容 |
| 存储 | 重复上传新增 0 行；按项目/动作/时间过滤并倒序；`max <= 0` 抛异常 |
| 客户端 | 上传路径为 `api/projects/{id}/audit` 且带角色头；解析 `accepted`；查询带 `projectId` 与 `since` |
| 服务端 | 无令牌 401、viewer 上传 403、非法 `since` 400、重复上传 `accepted: 0` |
| 回归 | `dotnet test PolyPane.slnx -c Release` 全绿，`dotnet build` 0 警告 |

验证结果：430 个用例全绿（新增模板/审计 11 个），构建 0 警告。服务端实测（`POLYPANE_TEAM_TOKEN=dev-token`）：

```
POST /api/projects/power-window/audit → 200 {"accepted":2}
POST 同一批再传                       → 200 {"accepted":0}
GET  /api/audit?since=...             → {"summary":{"total":2,...},"records":[...]}
POST /api/projects/.../audit (viewer) → 403
GET  /api/audit?since=not-a-date      → 400
```

界面：`team-templates.png` 显示预设下拉、`0/7 document(s) present` 清单与 `Apply rules`；`team-audit.png` 显示上传 38 行后的摘要（1 个项目、6 个动作）与导出目录 `.polypane/team`。

## 7. 边界与风险

- 模板是代码内置的：组织要新增预设必须改代码并发版，没有管理端；
- 应用模板覆盖当前项目裁剪，不做差异预览与撤销；原覆盖被 `config.json` 单文件覆盖，需靠 Git 找回；
- 审计上传只发最近 200 行，早期记录不会自动补齐；服务端没有保留策略；
- 聚合以服务端收到的行为准，不是各项目审计链的校验结果；本地 `audit.jsonl` 哈希链仍是唯一防篡改证据；
- PostgreSQL 代码路径未在 CI 覆盖（容器无数据库），只有内存实现与报告渲染被单测覆盖。

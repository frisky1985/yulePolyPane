# PolyPane 角色权限与审批流设计稿（M4.2：四眼审批与动作门禁）

日期：2026-12-25　基线：v2.6.0（`716f0ad`）
状态：已实现，随 v2.7.0 交付
来源：`docs/ROADMAP.md` M4“团队服务、PostgreSQL、权限审批”。v2.6.0 的团队服务只有一把共享令牌：任何持令牌的人都能推送快照，也能改团队视图，服务端无法区分“谁在看”“谁在批”。
本稿覆盖：角色模型、审批状态机、审批协议与存储、桌面端 APPROVALS 区域、动作门禁与边界。

## 1. 目标与边界

目标：在共享令牌之上加一层**角色**与**四眼审批**——查看开放，提交与决策分人，冻结基线/导出 ReqIF 可被门禁拦住直到有人批准。

明确不做（本版）：

- 不做账号体系：角色与姓名来自请求头与环境变量，令牌仍是唯一凭据，服务端不校验“Mia 真的是 Mia”；
- 不做组织、成员目录与权限管理界面（组织级模板属于 M4.3）；
- 不做通知：不批准就没人知道，需要评审者自己刷新；
- 不做审批到期、撤回后的再提交流水（历史记录保留在服务端，但界面只显示当前列表）。

## 2. 角色

| 角色 | 读团队视图 | 推送快照 | 提交审批 | 决策审批 |
| --- | --- | --- | --- | --- |
| `viewer` | 是 | 否 | 否 | 否 |
| `reviewer` | 是 | 是 | 是 | 是 |
| `admin` | 是 | 是 | 是 | 是 |

- 角色通过请求头 `X-PolyPane-Role` 传递（`viewer`/`reviewer`/`admin`，大小写不敏感）；
- 缺失或未知值回退到 `admin`，保证 v2.6.0 的旧客户端在加角色后仍可用；
- 桌面端从 `POLYPANE_TEAM_ROLE` 读取角色，缺省 `admin`；姓名从 `POLYPANE_TEAM_ACTOR` 读取，缺省为系统用户名。

关键取舍：**四眼规则对 `admin` 同样生效**。管理员可以决定任何人的请求，但不能决定自己的请求——否则“审批”退化成一次点击。撤回只能由提交者本人做。

## 3. 审批模型与状态机

`src/PolyPane.Core/Team/Approvals.cs`：

| 类型 | 说明 |
| --- | --- |
| `ApprovalKind` | 被门禁的动作：`BaselineFreeze`、`ReqifExport` |
| `ApprovalState` | `Draft → Pending → Approved / Rejected`，另有 `Pending → Withdrawn` |
| `ApprovalRequest` | id、项目、动作、标题、明细、修订号、状态、提交人/时间、决策人/时间、备注 |
| `ApprovalSubmission` | 桌面端提交的请求体（服务端分配 id） |
| `ApprovalWorkflow` | 三个转移：`Submit` / `Decide` / `Withdraw`，每个转移内嵌角色与状态校验 |
| `ApprovalGate` | 判断某动作在某项目、某修订上是否已有批准 |

规则：

- 提交必须是 `Draft`，且调用者至少是 `reviewer`；
- 决策必须是 `Pending`，且决策人不等于提交人（忽略大小写）；
- 撤回必须是 `Pending`，且撤回人等于提交人；
- 只有 `Draft` 存在于桌面端表单里，服务端只存 `Pending` 及之后的状态——没有“草稿同步”这种半成品语义。

## 4. 协议与存储

| 路由 | 方法 | 行为 |
| --- | --- | --- |
| `/api/approvals` | GET | 按 `projectId`、`state` 过滤，按提交时间倒序 |
| `/api/approvals/{id}` | GET | 返回单个请求，未知 404 |
| `/api/approvals` | POST | 校验角色后创建 `Pending` 请求，返回 201 与完整请求 |
| `/api/approvals/{id}/decide` | POST | 体为 `{"approve":bool,"actor":"...","note":"..."}`，非法转移 400，并发冲突 409 |
| `/api/approvals/{id}/withdraw` | POST | 体为 `{"actor":"..."}`，仅提交者可撤回 |

- 所有路由先过共享令牌（401），再做角色判断（403）；
- 决策与撤回用 **compare-and-swap**：`TryUpdateAsync(request, expectedState)`，内存实现比对状态，PostgreSQL 用 `UPDATE ... WHERE id = $1 AND state = $2`，两人同时决策只有一个成功（另一个 409）；
- 存储表 `approval_requests`（`id` 主键、`project_id`、`kind`、`state`、`submitted_by`、`submitted_at`、`decided_at`、`request jsonb`），首次访问幂等建表，`POLYPANE_TEAM_DATABASE` 配置时与快照表共用连接串；
- 未配置数据库时用 `InMemoryApprovalStore`，重启即清空。

## 5. 桌面端

- `TEAM` 卡片新增 `APPROVALS` 区域：角色、请求计数（待批/已批）、`Refresh`、`Request freeze`、`Request ReqIF`；
- 每行显示状态、动作、项目、修订号、提交人/决策人与备注；`Approve`/`Reject` 只在“待批、当前角色可决策、不是自己提交”时出现，`Withdraw` 只在“待批且自己是提交人”时出现；
- 审批操作成功后写本地审计：`approval.submit`、`approval.decide`、`approval.withdraw`（目标为请求 id），不触碰任何 Markdown；
- 角色与姓名只从环境变量读，界面不提供编辑框。

## 6. 门禁

`POLYPANE_TEAM_APPROVALS=required` 时，`Freeze baseline` 与 `Export ReqIF` 在动手前调用 `ApprovalGate`：

- 已有 `Approved` 且项目、动作、修订号匹配 → 放行；
- 有 `Pending` → 阻止并提示“等待某人的决定”；
- 最近一条是 `Rejected` → 阻止并带上拒绝备注；
- 没有请求 → 阻止并提示“该动作尚未申请审批”；
- 服务不可达 → **失败关闭**（阻止并报告原因），避免“连不上就默认通过”。

未设置该变量时门禁完全关闭，行为与 v2.6.0 一致。修订号语义：审批只覆盖申请时的那次修订（请求里修订号为空表示覆盖任意修订）；批准后修改文档导致修订变化，需要重新申请。

## 7. 验收

| 项 | 判据 |
| --- | --- |
| 角色解析 | `viewer`/`reviewer`/`admin` 大小写不敏感；缺失或未知回退 `admin` |
| 角色权限 | viewer 无推送/提交/决策；reviewer 与 admin 三者皆可 |
| 状态机 | 非 Draft 不可提交；非 Pending 不可决策/撤回；非提交人不可撤回 |
| 四眼 | 提交人（忽略大小写）与空姓名都不能决策 |
| 门禁 | 同项目同动作同修订的 Approved 放行；Pending/Rejected/缺失拒绝并给出原因 |
| 存储 | 项目/状态过滤与倒序；CAS 第二次更新失败；未知 id 返回 null |
| 客户端 | 提交带 `X-PolyPane-Role` 与 `Bearer`；决策/撤回路径正确；服务端错误转文案 |
| 服务端 | 无令牌 401、viewer 提交 403、自批 400、重复决策 400、他人撤回 400 |
| 回归 | `dotnet test PolyPane.slnx -c Release` 全绿，`dotnet build` 0 警告 |

验证结果：419 个用例全绿（新增角色/审批 19 个），构建 0 警告。服务端实测（`POLYPANE_TEAM_TOKEN=dev-token`）：

```
POST /api/approvals                          → 201 Pending（reviewer）
POST /api/approvals                          → 403（viewer）
POST /api/approvals/{id}/decide  actor=Ada   → 400 Four-eyes
POST /api/approvals/{id}/decide  actor=Mia   → 200 Approved
POST /api/approvals/{id}/decide（再发一次）   → 400 非 Pending
GET  /api/approvals?projectId=...&state=Approved → [Approved]
POST /api/approvals/{id}/withdraw actor=Mia  → 400 非提交人
POST /api/approvals/{id}/withdraw actor=Ada  → 200 Withdrawn
POST /api/projects/.../snapshots（viewer）    → 403
```

界面：Avalonia Headless + Skia 渲染真实控件树，`team-approvals.png` 显示 1 条 Pending（带 `Approve`/`Reject`）与 1 条 Approved（`decided by noah`）；`team-approvals-decided.png` 显示点击批准后两条均为 Approved、待批归零。

## 8. 边界与风险

- 角色是**声明**不是身份：持有令牌的调用者可以自称 admin，四眼规则只防误操作，不防恶意；
- 决策备注只存在服务端与界面，不写入项目审计（本地审计只记录“谁批准了哪个 id”）；
- PostgreSQL 审批表未在 CI 覆盖（容器无数据库），只有内存实现被单测覆盖；
- 门禁只覆盖 `Freeze baseline` 与 `Export ReqIF`；评审包导出、影响附件等仍可直接执行；
- 审批列表不自动刷新，需要点击 `Refresh`；无通知机制，评审者不会收到提醒。

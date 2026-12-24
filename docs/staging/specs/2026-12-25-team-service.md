# PolyPane 团队服务设计稿（M4.1：只读快照与 PostgreSQL）

日期：2026-12-25　基线：v2.5.0（`6636fa8`）
状态：已实现，随 v2.6.0 交付
来源：`docs/ROADMAP.md` M4“团队服务、PostgreSQL”。此前所有能力都在单机目录里：基线、审计、覆盖矩阵都只对本机可见，团队拿不到“各项目现在什么状态”。
本稿覆盖：快照模型、只读推送协议、PostgreSQL 存储、桌面端 TEAM 卡片与边界。

## 1. 目标与边界

目标：让团队看到一个**只读**的项目状态面板——每个项目最新的条目数、关系数、缺口数、存疑数与评估结论。

明确不做（本版）：

- 不做写回：团队服务永远不能改本地 Markdown，事实源仍在本机工作区；
- 不做多租户、组织、成员与权限（权限审批属于 M4.2）；
- 不做增量同步：每次推送都是一份完整快照，服务端 upsert 覆盖；
- 不做数据库迁移工具：建表语句幂等，字段演进靠后续版本单独设计。

## 2. 结构

| 组件 | 位置 | 职责 |
| --- | --- | --- |
| `TeamSnapshot` / `TeamProjectSummary` / `TeamCounts` | `src/PolyPane.Core/Team/TeamModels.cs` | 线协议模型，桌面与服务端共用 |
| `TeamSnapshotBuilder` | `src/PolyPane.Core/Team/TeamSnapshotBuilder.cs` | 从本地图与评估报告生成快照；不重算覆盖率 |
| `ITeamStore` / `InMemoryTeamStore` | `src/PolyPane.Core/Team/ITeamStore.cs` | 存储抽象与无数据库实现 |
| `TeamServerClient` | `src/PolyPane.Core/Team/TeamServerClient.cs` | 桌面端推送与列表读取 |
| `PolyPane.Server` | `src/PolyPane.Server/` | ASP.NET Core 最小 API + PostgreSQL |

关键取舍：**快照只搬运桌面已经算好的数字**。覆盖率的分子分母有矩阵自己的口径（只统计可测条目、区分 Retracted），如果在服务端再算一遍，团队面板就会和项目内的 Coverage 视图对不上。因此快照里没有覆盖率字段。

## 3. 协议

| 路由 | 方法 | 行为 |
| --- | --- | --- |
| `/health` | GET | `{"status":"ok","store":"memory|postgres","auth":"open|token"}` |
| `/api/projects` | GET | 按 `pushedAt` 倒序返回项目摘要 |
| `/api/projects/{id}` | GET | 返回完整快照，未知项目 404 |
| `/api/projects/{id}/snapshots` | POST | 校验令牌与版本后 upsert |

鉴权：配置 `POLYPANE_TEAM_TOKEN` 时要求 `Authorization: Bearer <token>`，用 `CryptographicOperations.FixedTimeEquals` 比较；未配置时开放（仅本地试用），`/health` 会显示 `auth: open`。

校验：路由里的项目 id 必须与体积内的 `projectId` 一致（否则 400），`version` 必须是 `TeamSnapshot.CurrentVersion`（否则 400，避免旧客户端写入新语义）。

## 4. 存储

PostgreSQL（`POLYPANE_TEAM_DATABASE` 为连接串时启用）：

```sql
CREATE TABLE IF NOT EXISTS team_projects (
    project_id text PRIMARY KEY,
    name text NOT NULL,
    revision text NOT NULL,
    status text NOT NULL,
    pushed_at timestamptz NOT NULL,
    baseline text NOT NULL DEFAULT '',
    summary text NOT NULL DEFAULT '',
    counts jsonb NOT NULL,
    snapshot jsonb NOT NULL
);
```

- 每个项目一行，`ON CONFLICT (project_id) DO UPDATE` 覆盖；`counts` 与整份 `snapshot` 都存 jsonb，列表查询只读 `counts`，详情直接反序列化整份快照；
- 建表在首次访问时执行，幂等；
- 未配置数据库时用 `InMemoryTeamStore`（`POLYPANE_TEAM_STORE=memory` 或干脆不设），重启即清空——本地试用与演示用的路径。

## 5. 桌面端

- 环境变量 `POLYPANE_TEAM_SERVER`（例如 `http://localhost:5290`）与 `POLYPANE_TEAM_TOKEN`；
- 过程视图底部新增 `TEAM` 卡片：服务器地址、本次会话最后一次推送的摘要、结果文案与 `Push snapshot` 按钮；
- 推送内容：项目 id（工作区文件夹名小写化并替换非 URL 安全字符）、名称、`Revision`、当前基线 id、条目/关系/缺口/存疑/文档计数、评估状态与摘要、推送时间；
- 成功推送追加 `team.push` 审计（目标为项目 id），失败只在卡片与状态栏报告，不改任何本地文件；
- 没有后台轮询：不点按钮就不会有网络请求。

## 6. 验收

| 项 | 判据 |
| --- | --- |
| 快照 | 计数与本地图/评估报告逐项一致；状态文案与评估一致 |
| 项目 id | 文件夹名小写化、非 URL 安全字符替换为 `-`、空名回退 `project` |
| 存储 | 同一项目两次推送只留最新一份；列表按推送时间倒序 |
| 客户端 | 推送带 `Bearer` 令牌、路径为 `api/projects/{id}/snapshots`；服务端错误转成结果文案而不抛异常 |
| 服务端 | 无令牌 401；路由 id 与体积 id 不一致 400；列表与详情返回同一份快照 |
| 回归 | `dotnet test PolyPane.slnx -c Release` 全绿，`dotnet build` 0 警告 |

验证结果：400 个用例全绿（新增团队相关 6 个），构建 0 警告。服务端实测（`POLYPANE_TEAM_TOKEN=dev-token`）：

```
GET  /health                                  → {"status":"ok","store":"memory","auth":"token"}
POST /api/projects/power-window/snapshots     → 401（无令牌）
POST /api/projects/power-window/snapshots     → 200 {"projectId":"power-window",...}
POST /api/projects/other/snapshots            → 400（路由 id 与体积 id 不一致）
GET  /api/projects                            → [{...}]
```

界面：Avalonia Headless + Skia 渲染真实控件树，`team-card.png` 显示推送成功后的卡片（`Pushed revision 47d7ad04 at 2026-12-25 01:35 · 12 item(s).`）。

## 7. 边界与风险

- PostgreSQL 代码路径未在 CI 覆盖（容器内没有数据库），只有内存实现被单测覆盖；建表与 upsert 语句需在真实库上手工验证。
- 令牌是单一共享密钥，不区分调用者；撤销只能改环境变量并重启。
- 无写回与冲突解决：本地是唯一事实源，团队面板可能滞后于最新本地状态，`pushedAt` 是判断依据。
- 快照里不含条目明细，团队面板看不到“哪一条缺什么”；跨项目审计与明细查询属于 M4.3。
- `POLYPANE_TEAM_SERVER` 只能通过环境变量配置，界面里不能改。

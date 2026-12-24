# PolyPane 过程保障视图设计稿：需求 × 验证用例矩阵

日期：2026-12-25　基线：v2.2.0（`bf1948c`）
状态：已实现，随 v2.3.0 交付；第 8 节批量编辑与多选回滚随 v2.4.0 交付
来源：`docs/ROADMAP.md` M2 扩展“过程保障视图”。此前 `Trace matrix` 只能看“条目 × 过程”的缺口，看不到“某条需求到底被哪个用例验证”，只能翻 Markdown 的 `verified_by`。
本稿覆盖：覆盖矩阵（A）、聚焦链路（C）、矩阵内编辑与快照回滚、连接器同步新鲜度提示、批量编辑与多选回滚。

## 1. 目标与边界

- 目标：把“需求 → 验证用例”的关联变成**可看、可查、可改**的一等对象，而不是埋在声明里的字段。
- 事实源不变：写回仍然落在 Markdown 的 `polypane` 块；飞书/GitLab 来源的节点只读。
- 语义不变：只使用既有 `verified_by` 与 `TraceLinkStatus`，不新增节点类型、不新增关系类型、不新增判定规则。
- 派生数据仍可丢：`.polypane/trace/link-edits.json` 可删，删后只是失去回滚历史。

## 2. 视图结构

`PROCESS ASSURANCE` 新增 `Coverage` 模式（与 V model / Matrix / Trace matrix / Drill / Links / Grid 并列）：

| 区块 | 内容 |
| --- | --- |
| KPI | Verified / Suspect / No test / Tests（列数）/ Coverage（仅统计可测条目） |
| 矩阵 | 行＝需求类条目，按 SYS.1→SYS.3→SWE.1→SWE.3 排序并按层级缩进；列＝所有测试类条目，按用例层级排序；单元格＝一条 `verified_by` |
| 状态列 | `Verified` / `Suspect` / `No test` / `Retracted` / `Inspection` |
| 关系详情 | 选中单元格后显示 `TYPE / ENDPOINTS / 一致性说明` 与 `Link`·`Unlink` |
| EDIT HISTORY | 最近 3 条编辑快照，逐条显示动作、文件、时间；每条可勾选，`Undo selected` 一次回滚多条 |
| 聚焦链路 | 选中条目后按 Requirement / Architecture / Design / Code / Tests 平铺，缺口与存疑标在节点上 |

行缩进与列层级直接复用既有 `TraceNodeKind` 判定；`StakeholderRequirement`、`Problem`、`ChangeRequest` 归入 `Inspection`，不参与测试列统计。

## 3. 状态语义

| 状态 | 判定 | 含义 |
| --- | --- | --- |
| Verified | 存在 Active `verified_by` | 链接有效，两端修订一致 |
| Suspect | 存在 Suspect `verified_by` | 链接在，但条目在用例记录之后被改过 |
| No test | 无任何 `verified_by` | 该层级没有被验证 |
| Retracted | 只有 Retracted `verified_by` | 链接被显式删除，不静默消失，也不算覆盖 |
| Inspection | 审查类条目 | 不适用测试列，单独显示 |

覆盖率的分子/分母都只算可测条目（排除 `Inspection`）。

## 4. 编辑与回滚

- `Edit links` 开关是唯一的写入入口；关闭时只读，按钮与提示都明确说明会写哪个文件。
- `Link` → 在条目自己的 `polypane` 块追加 `verified_by`；`Unlink` → 从同一块移除。写入由 `TraceLinkEditor` 完成：只重写 `id` 匹配的那一块，其余字节保持原样，临时文件 + `File.Move` 原子落盘。
- 每次成功写入把**整份文件编辑前后的原文**记入 `.polypane/trace/link-edits.json`（保留 20 条），并落 `trace.link` / `trace.unlink` 审计。
- `Undo last edit` 与历史列表的 `Undo` 走同一个核心方法：回滚前比对文件当前内容与快照里的「编辑后」文本，不一致就拒绝，绝不覆盖手工修改；成功后落 `trace.undo` 并自动重扫。
- 只有**同一文件的最新一条**快照可回滚：更早的快照对应的文本已被后续编辑覆盖，强行回滚会丢改动。

## 5. 同步新鲜度

连接器卡片不再只写“上次同步时间”，而是判断是否过期：

- 阈值 `TraceSyncFreshness.DefaultThreshold` = 24 小时；
- 超过阈值或从未同步，摘要前加 `Stale · `；
- 判定与文案在 Core 中可单测（`TraceSyncFreshness.Describe`）。

不新增后台调度：提示是读取派生文件得出的结论，不做隐式网络请求。

## 6. 批量编辑与多选回滚

单条 `Link`/`Unlink` 在需求多、用例少时要重复几十次，因此补两条批量路径：

- **批量关系编辑**：工具栏 `Multi-select` 打开后每行出现勾选框，右侧 rail 出现 `BATCH` 面板——显示已选条数、目标层级下拉（取自当前矩阵的所有测试列）与 `Link all` / `Unlink all`。
  - 只处理**该目标列状态符合动作**的行：`Link all` 跳过已经是 Active 的格子，`Unlink all` 跳过没有链接的格子，因此重复点击是幂等的，也不会误删其他层级的链接。
  - 逐条调用 `TraceLinkEditor`（每条仍单独落快照与 `trace.link`/`trace.unlink` 审计），最后只重扫一次图，避免 N 次全量扫描。
  - 关闭 `Multi-select` 时清空勾选与目标层级；关闭 `Edit links` 时整块批量面板禁用。
- **多选回滚**：历史条目左侧勾选框，标题行 `Undo selected` 一次处理所有勾选项。
  - 仍逐条走同一个 `UndoAsync`：同文件只有最新一条能通过文本比对，其余会被拒绝并计入失败；
  - 结果文案给出成功数与最多 3 条失败原因，不静默跳过；
  - 未勾选时返回 `No snapshots were selected.`，不做任何写入。

批量不等于事务：成功的条目保留回滚结果，失败的条目原样不动，用户可从失败原因判断是先手改还是先回滚最新一条。

## 7. 验收

| 项 | 判据 |
| --- | --- |
| 矩阵 | 每条需求都能看到每个层级的用例；`Only gaps & suspect` 只留问题行 |
| 聚焦链路 | 选代码单元也能向上看到需求、架构、设计，用例节点不展开 |
| 编辑 | `Link`/`Unlink` 后文件变化、矩阵状态随之变化，撤销后恢复 |
| 回滚 | 手工改过的文件拒绝回滚；同文件更早快照拒绝回滚 |
| 新鲜度 | 超过 24 小时的快照显示 `Stale ·`，刚同步显示正常 |
| 批量编辑 | 勾选多条后 `Link all`/`Unlink all` 只改目标层级，重复点击不产生重复声明，状态文本给出条目数 |
| 多选回滚 | 勾选多条后 `Undo selected` 恢复同文件最新一条并报告其余被拒的条目 |
| 回归 | `dotnet test PolyPane.slnx -c Release` 全绿，`dotnet build` 0 警告 |

验证结果：390 个用例全绿（新增快照历史 7 个、新鲜度 5 个、事件中转 9 个），构建 0 警告；截图 `coverage-view.png`、`coverage-history.png`、`coverage-batch.png` 由 Avalonia Headless + Skia 渲染真实控件树得到。

## 8. 边界与风险

- 编辑只支持 `polypane` 块；写入时该块会规范化为单行紧凑 JSON，diff 变大但可预测。
- 快照保存整份文本，文件很大时占用相应空间（上限 20 条）；不提供“清空历史”按钮，删文件即可。
- `Suspect` 是**扫描对比**得出的状态，不是持久标记：再次扫描后若两端修订重新一致，链接会回到 `Verified`。
- 链路卡片上的 `Suspect link` 表示“该条目参与了一条存疑关系”，与矩阵里“验证关系存疑”不是同一口径，文案已分开。
- 飞书/GitLab 节点在矩阵中可见但不可编辑，点了会提示来源不可写。
- 批量编辑的目标层级不记忆，每次打开 `Multi-select` 都要重选；批量不走事务，部分失败会如实报告。

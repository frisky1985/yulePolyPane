# PolyPane Excel 模板导入闭环设计稿（M2 扩展）

日期：2026-12-25　基线：v2.8.0（`6217b24`）
状态：已实现，随 v2.9.0 交付
来源：`docs/ROADMAP.md` M2“Word/Excel 导入闭环”。v1.4.0 的导入器只认“表头在第一行、无合并单元格、无关系列”的表格，导入专业 ASPICE 4.0 模板时整页跳过，且生成的 Markdown 只有节点、没有关系。
本稿覆盖：表头探测与元数据行、合并单元格展平、下游/测试用例列到关系的推断、渲染与旧行为兼容、界面开关、验收与边界。

## 1. 目标与边界

目标：让带有封面、双语表头、合并单元格的专业 ASPICE 表格式模板不再“整页跳过”，并在只有 Excel 作为输入时也能得到节点 + 关系，而不是导入后再手工补 `links`。

明确不做（本版）：

- 不做模板字段全量映射：只认 `id/title/kind/owner/status` 与下游、测试用例列，其余列作为表格文本保留；
- 不为硬件（HWE）、MAN、SUP 过程引入新节点类型与关系规则，这些工作表只产出表格与条目；
- 不推断“同一行内跨列”的语义关系（例如“来源”列），关系只来自下游/测试用例列；
- 不修改源文件，也不改写既有 Markdown（仍是“追加 + 独立校对清单”）。

## 2. 表头探测与元数据行

`TraceExcelImporter.AppendSheet`：

- 表头 = 第一个含标识列的物理行。标识列判定 `IsIdentifierHeader`：规范化后等于 `id`、`identifier`，或以 `id`、`identifier`、`标识` 结尾（覆盖“涉众需求标识 Stakeholder Requirement ID”这类双语表头）；
- 找不到标识列时回退到第一个非空行，与旧版一致；
- 表头以上的行按元数据跳过（封面、项目名、负责人），每页产出一条 `SkippedMetadataRow` 提示，数量与行数一致；
- 行号改用 `RowIndex` 绝对值，不再假设数据从第 2 行连续开始。

## 3. 合并单元格

旧版遇到 `MergeCells` 就 `UnsupportedTable` 跳过整页。新版按矩形范围展平：

- 解析 `A1:C1` 形式引用，行号为绝对行；带 `$` 的引用不解析（模板中不出现）；
- 只填充**没有显式单元格**的格子，左上值向下/向右复制；已有值的格子不被覆盖；
- 展平了至少一个格子时，该页产出一条 `FlattenedMergedCells` 提示，提醒核对表头；
- 合并的标题行展平后通常落在表头之上，按元数据跳过，不会污染表格。

## 4. 关系列与推断

`TraceExcelImportOptions.InferLinks`（默认 `true`，界面可关）打开时：

- 关系列按表头规范化文本识别：含 `下游`/`downstream` → 下游列；含 `测试用例`/`验证用例`/`testcase`/`verificationcase` → 测试用例列；关系列不参与标识列判定；
- 单元格按 `;` `,` `，` `、` `/` 与换行切分，去掉 `[[ID]]` 外壳，截断 ID 之后的标题或注释，只接受形如 `SYS2-001` 的标识（自由文本描述静默忽略）；
- 目标标识在工作簿内不存在 → `UnknownLinkTarget` 提示，不写该边；
- 关系按“源种类 → 目标种类”推断，测试类目标（SYS.4/5、SWE.4/5/6）一律 `verified_by`，其余查表：

| 源 → 目标 | 关系 |
| --- | --- |
| StakeholderRequirement → SystemRequirement | `refines` |
| SystemRequirement → SystemArchitecture / SoftwareArchitecture | `allocated_to` |
| SystemArchitecture → SystemArchitecture / SoftwareArchitecture | `allocated_to` |
| SoftwareRequirement → SystemRequirement / SystemArchitecture | `allocated_to` |
| SoftwareRequirement → SoftwareArchitecture / SoftwareDetailedDesign / CodeUnit | `implements` |
| SoftwareArchitecture → SoftwareDetailedDesign / CodeUnit | `implements` |
| SoftwareDetailedDesign → CodeUnit | `implements` |

- 表里没有的组合 → `UnmappedLinkRelation` 提示，不猜边；
- 同一 `(关系, 目标)` 去重，避免 `DuplicateRelation` 诊断。

工作表种类仍按“配置 > 过程名 > 中文名提示 > 枚举名 > 默认”解析。中文提示覆盖 `涉众需求`、`系统需求`、`系统架构`、`系统集成`（优先于 `系统验证`）、`系统合格性`、`软件…`、`代码单元`、`软件单元/单元验证`，因此“系统架构元素清单”会落成 `SystemArchitecture`。

## 5. 渲染与兼容

- `TraceImportDeclaration.Render` 增加可选 `links` 参数，输出 `{"type":"allocated_to","target":"SYS3-001"}`；无关系时仍是 `"links": []`，与 v1.4.0 字节级一致；
- 声明在全部工作表解析完后统一渲染：先建 `标识 → 种类` 表，再逐行推断，跨页前向引用（`SYS2` 指向后面的 `SYS3`）可用；
- 表格与声明的顺序保持“每页表格后紧跟该页声明”，与旧输出结构一致。

## 6. 界面

IMPORT EXCEL 面板新增 `Infer links from downstream / test-case columns` 勾选框（默认勾选，仅 Excel 可见）；切换时用记住的源文件路径就地重新解析，预览、条目、校对清单同步刷新，仍未写盘。

## 7. 验收

| 项 | 判据 |
| --- | --- |
| 样例闭环 | `examples/aspice-traceability/traceability.xlsx` 直接导入得到 34 条目、36 关系（`refines` 1、`allocated_to` 11、`implements` 9、`verified_by` 15），与同目录 `traceability.md` 逐项一致 |
| 缺口识别 | 评估仍报 23 条缺口；故意留下的 `SWE3-003`（缺 CodeUnit）与 `SWE1-004`（缺合格性测试）都被点名 |
| 表头/元数据 | 前置 3 行元数据 + 第 4 行表头：表格从表头开始，元数据不入 Markdown，产出 `SkippedMetadataRow` |
| 合并单元格 | 合并标题行展平后仍能识别真正的表头，产出 `FlattenedMergedCells`；不再整页跳过 |
| 关系推断 | 下游列推出 `refines`/`allocated_to`/`implements`，测试用例列推出 `verified_by`；未知目标、无规则组合各产提示且不写边 |
| 标识解析 | `[[ID]]`、`;`、`，`、`、`、换行与“ID + 标题”混合单元格都能取出 5 个目标 |
| 兼容 | `InferLinks = false` 时输出与旧版一致，校对清单为空 |
| 回归 | `dotnet test PolyPane.slnx -c Release` 全绿，`dotnet build` 0 警告 |

验证结果：435 个用例全绿（导入相关新增 5 个、改写 1 个），构建 0 警告。

真实模板实测（`ENG_TP_需求追踪表_V1.0.xlsx`，9 个清单页）：

```
空白模板   → 0 条目、34 条校对提示（26 缺标识 + 8 元数据行）
填写 4 行  → 4 条目、2 关系（refines 1、allocated_to 1）
             其余诊断为真实缺口（SYS2-002 无下游、SYS3-001 无下游）
```

## 8. 边界与风险

- 中文工作表名映射是启发式：`网络安全需求`、`硬件需求清单` 这类没有对应节点类型的工作表仍落到默认种类，需要靠 `kind` 列或 `SheetKinds` 指定；
- 封面、履历、变更记录页没有标识列，只产出表格与“缺标识”提示，不会变成条目；
- 下游/测试列里的自由文本（“见系统架构第 3 章”）无法变成关系，只能靠人工补 `links`；
- 纵向大范围合并会被逐行复制左上值，可能把一段说明复制进多行，需要在校对清单里复核；
- HWE、MAN、SUP 不在 `TraceProcessRules` 覆盖范围，导入后不会参与 SYS/SWE 缺口评估。

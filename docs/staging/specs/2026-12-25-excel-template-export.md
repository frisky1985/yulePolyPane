# PolyPane Excel 模板回填导出设计稿（M2 扩展）

日期：2026-12-25　基线：v2.9.0（`78979db`）
状态：已实现，随 v2.10.0 交付
来源：`docs/ROADMAP.md` M2“Word/Excel 导入闭环”。v2.9.0 让专业 ASPICE 模板能被导入，但交付物仍停在 Markdown 与评审包；审核方要的是组织自己的 `.xlsx` 模板。
本稿覆盖：共享布局识别、数据行回填、关系逆映射、生成标记与哈希、界面入口、验收与边界。

## 1. 目标与边界

目标：Markdown 仍是唯一真源；把当前图回填进用户自己的 `.xlsx` 模板副本，保留封面、合并单元格与样式，审核方拿到的就是组织模板文件。

明确不做（本版）：

- 不回写：导出物重新导入时只提示“这是导出副本”，不把 Excel 的改动合并回 Markdown；
- 不新增列、不改表头、不动封面与履历页：模板没有的列就是没有；
- 不写公式、下拉校验与条件格式：只写值；
- 不建页：模板没有对应清单页的节点种类不导出，只在结果里报告数量。

## 2. 共享布局识别

新增 `TraceExcelLayout`，把 v2.9.0 导入器里的判定抽出来，导入与导出读同一套规则，避免“导出写进去、导入读不出来”：

| 角色 | 判定（表头规范化后） |
| --- | --- |
| `Identifier` | `id`、`identifier`、以 `id`/`identifier`/`标识`/`编号` 结尾 |
| `Downstream` | 含 `下游`、`downstream` |
| `TestCase` | 含 `测试用例`、`验证用例`、`testcase`、`verificationcase` |
| `Title` | 以 `title`/`name`/`subject`/`标题`/`名称` 结尾 |
| `Kind` | 以 `kind`/`type`/`类型`/`种类` 结尾 |
| `Owner` | 以 `owner`/`responsible`/`负责人`/`责任人`/`所有者` 结尾 |
| `Status` | 以 `status`/`状态` 结尾 |

关系判定同样共享：测试类目标一律 `verified_by`，其余查“源种类 → 目标种类”表；工作表种类仍按“配置 > 过程名 > 中文名提示 > 枚举名 > 默认”。

## 3. 回填规则

`TraceExcelTemplateExporter.ExportFile(templatePath, targetPath, graph)`：

1. `File.Copy` 到目标路径后再打开写入；目标与模板同一路径直接抛 `ArgumentException`（模板只读）；
2. 每个工作表按第 2 节找表头（第一个含标识列的行）；没有标识列 → 整页不动并记一条说明；
3. 表头以下所有数据行先清空值（保留单元格、边框、行高与样式），模板自带的示例行不会带进导出；
4. 从表头下一行开始按 `id` 升序写节点：`id/title/kind/owner/status` 写对应列，关系写两列（见下）；
5. 节点多于模板预留行时按 `RowIndex` 递增追加；少于时空行留白；
6. 新单元格样式继承“第一个数据行同列”的样式，取不到则用表头行；
7. 写 `PackageProperties`：`Keywords` 追加 `polypane-export`，`Description` 写节点数、关系数与 SHA-256（对节点与关系规范化排序后取哈希），`LastModifiedBy = PolyPane`。

关系逆映射（与导入推断互逆）：

| 关系 | 写入列 |
| --- | --- |
| `refines` / `allocated_to` / `implements` | 下游元素列 |
| `verified_by` | 测试用例列 |
| `affects` | 不写 |

同一列多个目标去重后 `; ` 连接，按标识稳定排序；状态为 `Retracted` 的关系不导出。

## 4. 导入侧识别导出副本

`TraceExcelImporter.Convert` 读 `PackageProperties.Keywords` 命中 `polypane-export` 时，在清单第一条写 `ExportedCopy`：提示改 Markdown 后重新导出，不要改副本，并带上导出摘要（节点数、关系数、哈希前缀）。其余解析完全不变，副本仍可当作普通工作表导入做对照。

## 5. 界面

EXPORT 区新增 `XLSX TEMPLATE` 小节：`Fill template` 选一份 `.xlsx`（`PickFileAsync` 过滤 `.xlsx`），写出 `<项目>/exports/trace-template.xlsx`；状态区显示节点/关系/页数与哈希前缀，模板无对应页或缺少标识列时逐条列出说明；`Locate template` 在 Files 视图定位输出。导出成功追加 `review.export` 审计（目标 `template`）。

## 6. 验收

| 项 | 判据 |
| --- | --- |
| 共享识别 | 双语表头“系统需求标识 System Requirement ID / 标题 Title / 下游元素 Downstream Element / 测试用例 Test Case”全部命中 |
| 数据回填 | 示例行被清空，节点写在第 1 数据行起；`id/title/owner/status` 与关系列正确 |
| 版式保留 | 合并单元格、封面行、表头保持原样；模板文件本体未被修改 |
| 拒绝覆盖 | 目标路径等于模板路径抛 `ArgumentException` |
| 缺标识列 | 整页不动、示例值保留，结果里记一条说明 |
| 生成标记 | 副本带 `polypane-export` 与哈希；重新导入产出 `ExportedCopy` 提示 |
| 往返一致 | 12 页样例模板：导出 34 节点 / 36 关系，回读仍 34 / 36，哈希与源图一致，诊断 23 条不变 |
| 回归 | `dotnet test PolyPane.slnx -c Release` 全绿，`dotnet build` 0 警告 |

验证结果：440 个用例全绿（导出新增 5 个），构建 0 警告。

真实模板实测（`ENG_TP_需求追踪表_V1.0.xlsx`，含封面、合并标题与 9 个清单页）：

```
导出样例图 → 18 节点 / 34 关系 / 6 页
  页 1-3 保留封面两行与合并标题，数据行从第 5 行写入
  未命中的 3 个非追溯页原样保留（网络安全、硬件需求、硬件设计）
  缺页种类逐条报告：CodeUnit 2、UnitTest 2、SWE.5 3、SWE.6 2、SYS.4 3、SYS.5 4
回读副本  → 18 节点 / 19 关系，首条提示为 ExportedCopy
```

## 7. 边界与风险

- 模板没有的清单页不会自动创建，相关种类只报告不导出；
- `kind` 列只在模板自身带该列时写入，否则种类靠工作表名推断（导出与导入使用同一提示表）；
- 数据区会被清空：模板里写在数据行的说明文字会丢失，需要放在表头以上；
- 样式只继承第一个数据行；追加行没有边框与行高，复杂模板需要预留足够的空白行；
- 公式、数据校验、条件格式不写；被清空值的单元格如果带公式，公式仍在，可能显示旧结果；
- 仍不做回写：副本人为编辑后再导入，只会得到对照关系，改动需回到 Markdown。

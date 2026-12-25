# 验证方法与结果列的往返

- 版本：v2.16.0
- 关联：[属性列导入](2026-12-25-attribute-columns.md)

## 1. 问题

v2.15.0 打通了 `owner`/`status`，但 v 模型两侧还有两列审核方一定会填：验证方法（分析/审查/测试/演示）与验证结果（通过/失败/阻塞/未执行）。这两列此前既不进模型，也不进补丁，更不会回填模板。

## 2. 设计

### 2.1 列识别

`TraceExcelLayout.ResolveRole` 增加两个角色，顺序放在 `Status` 之后、且 `Result` 先于 `Verification`：

| 角色 | 判定（表头规范化后） |
| --- | --- |
| `Result` | 含 `result`、`结果` |
| `Verification` | 含 `verification`、`验证方法`、`验证方式` |

“验证结果 Verification Result”因此归为结果列，不会被当成方法列。

### 2.2 值归一

`TraceImportItem` 增加 `Verification`、`Result`（空串表示来源没有该列）。归一规则与状态一致：先精确匹配规范值，再查别名表（小写、去非字母数字、保留中文）。

| 验证方法常见写法 | 规范值 |
| --- | --- |
| 分析、analysis | `analysis` |
| 审查、检查、走查、评审、review、inspection | `inspection` |
| 测试、试验、test | `test` |
| 演示、示范、demonstration | `demonstration` |

| 结果常见写法 | 规范值 |
| --- | --- |
| 通过、已通过、合格、OK、passed | `pass` |
| 失败、不合格、不通过、NG、failed | `fail` |
| 阻塞、挂起、blocked | `blocked` |
| 未执行、未运行、待测、pending、not executed | `not_run` |

不认识的词分别产出 `UnknownVerification` / `UnknownResult`，值留空。

### 2.3 贯通

- **声明**：`TraceImportDeclaration.Render` 在 `attributes` 写 `verification` / `result`，并默认取条目自身的值，调用方无需再传参。
- **差异**：`TraceImportDiffer` 比较这两个属性，产出 `verification 'inspection' → 'test'`、`result 'pass' → 'fail'`。
- **补丁**：`TraceImportPatcher` 改写 `attributes.verification/result`，其余属性保留。
- **模板回填**：`TraceExcelTemplateExporter` 在模板有对应列时写值，未识别列不新增。

## 3. 边界

- 只认上表词汇；`N/A` 之类不猜测。
- 结果列不触发缺口判定（缺口仍由关系决定），它只是证据。
- 模板没有这两列时不追加列。

## 4. 验收

- Excel：`验证方法 Verification Method` / `验证结果 Verification Result` 下 `测试/评审/分析` 与 `通过/未执行/阻塞` 正确归一，`??` 各产一条提示且值为空；生成的声明带 `verification`/`result`。
- 差异：两项变化各产一条 `Changed`；无该列时不误报。
- 补丁：改写后 `attributes.verification/result` 生效。
- 模板：导出副本第 5 行 `G/H` 列分别为 `test`/`pass`。
- 全量 `dotnet test`：467 全绿；`dotnet build`：0 警告。

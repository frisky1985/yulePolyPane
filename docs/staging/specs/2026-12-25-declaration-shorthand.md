# 声明最小语法：字符串关系与种类别名

- 版本：v2.12.0
- 关联：[使用友好度评估](../assessments/2026-12-25-usage-friendliness.md) 改进项 1

## 1. 问题

建立一条追溯要手写完整 JSON：

```json
{"id":"SYSR-001","kind":"SystemRequirement","processes":["SYS.2"],"attributes":{"owner":"alice","status":"approved"},"links":[{"type":"allocated_to","target":"SYSA-001"}]}
```

三类摩擦：关系写成对象数组（最常改动、最易写错）、`kind` 必须精确匹配枚举名、`processes` 与 `attributes` 的键要记。这是把非编程角色挡在门外的主要原因。

## 2. 设计

### 2.1 关系字符串

`links` 数组的元素可以是对象（原样保留），也可以是字符串，支持三种语序，解析时与大小写、空格无关：

| 写法 | 含义 |
| --- | --- |
| `"SYSA-001 allocated_to"` | 目标在前 |
| `"verified_by SYSQ-001"` | 关系在前 |
| `"SYSR-001 -> allocated_to -> SYSA-001"` | 三元式，取最后一个标识符为目标 |

规则：

- 分词后第一个能解析成关系名的记号作为关系，其余记号中的**最后一个**作为目标；`->`、`=>`、`:` 视为分隔符。
- 无法解析出关系时，产出既有 `UnknownRelationKind` 诊断并丢弃该条，消息中列出三种写法。
- 目标不是合法标识符时，产出既有 `MissingLinkTarget` 诊断。

示例：

```json
{"id":"SYSR-001","kind":"sys2","title":"Brake force","links":["SYSA-001 allocated_to","SYSQ-001 verified_by"]}
```

### 2.2 种类别名

`TraceNodeKindLabels.TryParse` 统一解析：

- 枚举名，忽略大小写与 `空格 / _ / - / .`：`SystemRequirement`、`system requirement`、`software_detailed_design` 等价。
- 过程简写：`SYS.1`–`SYS.5`、`SWE.1`–`SWE.6`（同时接受 `sys2`、`SWE-4`）。
- 无歧义别名：`stakeholder`、`code`、`sourcecode`、`unit test`。
- 有歧义的词（`requirement`、`design`）与领域外过程（`HWE.1`）仍然拒绝，避免猜错种类。

## 3. 兼容性

- 对象形式 `{"type","target"}` 的行为、诊断与输出完全不变；导入器、模板、链路编辑器写出的仍是对象形式。
- `TraceNodeKindLabels.TryParse` 比原来的枚举精确匹配更宽松，只放宽、不收紧；原先能解析的值解析结果不变。
- `[[ID]]` 行内引用仍然只产生内联引用与诊断，**不产生关系边**；需要边时用上面的字符串写法。

## 4. 验收

- 三条字符串写法产出相同的 `refines`/`allocated_to`/`implements`/`verified_by`/`affects` 声明，图里关系数一致。
- `"SYSA-001"` 这种没有关系的字符串：0 条关系 + 1 条 `UnknownRelationKind`。
- 对象写法回归：3 个既有用例与全量测试不变。
- 种类别名：`code`→`CodeUnit`、`sys3`→`SystemArchitecture`、`SYS.5`→`SystemQualificationTest`；`requirement`/`design`/`HWE.1` 被拒绝。

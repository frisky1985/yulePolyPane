# P1 — 可验证的审批签名

目标：把「文件里写着谁批准了」升级为「能验证是谁批准的」，同时让并发覆盖从静默丢数据变成明确报错。P2（审计外锚定）与 P3（CI 校验）不在本规格内，但这里的负载格式与密钥库布局要为它们留出入口。

## 非目标

- 不做工具内 ACL：文件即事实来源，桌面端做不出真实权限，只会制造安全感。
- 不做服务端、账号体系、SSO。身份来自本地密钥对，授权仍属流程。
- 不改变无密钥时的现有行为：没有签名密钥的项目，审批照旧是「声明制」，只是界面明确标注 `unverified`。

## 1. 审批负载

一次审批 = 一个可签名的最小事实集。规范化为单行 JSON，字段顺序固定（序列化顺序即规范顺序），不缩进：

```json
{"schema":"polypane.approval/1","documentId":"SUP-1-001","version":"v1.0","contentHash":"sha256:…","decision":"Approved","actor":"张工","at":"2027-01-01T08:30:00Z","keyId":"…"}
```

| 字段 | 含义 | 说明 |
| --- | --- | --- |
| `schema` | 负载版本 | 升级格式时换值，旧签名仍可验证 |
| `documentId` | 文档标识 | 规范化 id（大写、去空格） |
| `version` | 文档版本 | 取自文档块 |
| `contentHash` | 文档文件内容的 SHA-256 | 绑定「签的是这一版」；文件改动后签名自动失效。实现取整个 `.md` 文件（托管文档文件通常只含一个块，等价于块哈希；多块文件中任何改动都会让签名变 `Stale`，这是偏向保守的选择） |
| `decision` | 决策 | 状态机里的目标状态名 |
| `actor` | 声明的人 | 与 `keyId` 不一致时界面提示「声明人与签名者不同」 |
| `at` | UTC 时间戳 | ISO-8601，秒级 |
| `keyId` | 签名密钥标识 | 公钥 SPKI 的 SHA-256 前 16 字节，Base64url |

签名算法：ECDSA P-256 + SHA-256，签名值为 DER 编码后 Base64。选它而不是 Ed25519 的理由是 .NET 运行时内置、无需第三方库；签名随机化不影响验证的确定性。

## 2. 密钥与信任库

全部在项目内，随 Git 走：

```
.polypane/trace/keys/local.pem            私钥（PKCS#8 PEM），必须进 .gitignore
.polypane/trace/trust/keys/<keyId>.pem    公钥（SPKI PEM），提交进仓库
.polypane/trace/trust/keys/<keyId>.json   {"name":"张工","addedAt":"…"}
.polypane/trace/approvals/<documentId>.jsonl  每行一条 TraceApprovalRecord
```

规则：

- 第一次审批前，若无 `local.pem`，界面提供「创建签名密钥」；创建即写入私钥并登记公钥，`name` 取当前用户名，可改。
- 私钥缺失或不在 `.gitignore` 内时，界面给出明确警告（私钥进了仓库等同于把签名交给所有人）。
  **已实现**：`TraceKeyHygiene` 在创建密钥时把 `.polypane/trace/keys/` 追加进既有的 `.gitignore`（没有该文件时不擅自创建）；
  闸门 `key.exposed` 在私钥已被 git 跟踪时**阻断**、未被忽略时告警；签名状态行追加同一句提示。
- `keyId` 不在信任库 → 状态为 `unverified`（不是 `invalid`）：可能是别人用未登记密钥签的，不能断言伪造。
- 信任库本身被改（公钥替换）→ 已签记录变为 `invalid`，因为负载里的 `keyId` 与公钥不再匹配。

## 3. 验证状态

文档详情处显示一条状态，取值：

| 状态 | 判定 | 界面文案 |
| --- | --- | --- |
| `Missing` | 无签名记录，且文档处于已批准状态 | `Approval declared, not signed` |
| `Verified` | 签名有效、公钥在信任库、`contentHash` 与当前内容一致 | `Signed by <name> (<keyId 前 8 位>) · <at>` |
| `Stale` | 签名有效但 `contentHash` 与当前内容不符 | `Signed content changed after approval` |
| `Unverified` | 签名有效但公钥未登记 | `Signed by an unregistered key` |
| `Invalid` | 签名验证失败或与记录不符 | `Signature does not verify` |

`Stale` 是本设计最重要的一档：它把「批准后又改了内容」从「没人发现」变成「界面明确红字」。

## 4. 写入路径的并发保护

**已实现。** `TraceWriteGuard` 是判据，App 的写入口是执行点。

所有 Markdown 写入（模板创建、块编辑、导入落盘、AI 提案应用）统一走一个写入口：

1. 写入前记录目标文件的内容哈希与 `mtime`；
2. 提交时再次读取并比对——不一致即中止，返回 `Conflict` 而不是覆盖；
3. 一致时写临时文件、`File.Replace`/`File.Move(overwrite)` 原子替换，保留原编码（BOM）与换行风格；
4. 冲突时界面提示「文件已被外部修改，已停止写入」，并给出重载后再试的路径。

这不是锁：无法阻止他人绕过工具改文件。它保证的是 **工具自己不会静默覆盖别人的改动**。

落地细节：`ReadTextAsync` 除文本与 BOM 外还返回原始字节的 SHA-256，六处读-改-写（文档状态转换、整篇保存、块编辑、删除条目、模块行改名、AI 提案应用）都把这个哈希传给 `WriteMarkdownAsync`；不匹配时写入被拒绝并给出「文件已在磁盘上被修改」的提示，调用方不重扫、不改状态，原文件字节不动。没有期望哈希的写入（新建模板、草稿）不受影响。

## 5. 验收

| 用例 | 断言 |
| --- | --- |
| 生成密钥 → 签名 → 验证 | `Verified`，`keyId` 与登记公钥一致 |
| 篡改负载任一字段 | `Invalid` |
| 内容改动后验证 | `Stale` |
| 用未登记密钥签名 | `Unverified` |
| 无签名且文档已批准 | `Missing`，且原有流程未被阻断 |
| 私钥文件权限/位置检查 | `.gitignore` 未覆盖时给出警告（不阻断） |
| 写入前文件被外部改动 | 返回 `Conflict`，原文件字节不变 |

已落地的自动化用例：

- `tests/PolyPane.Core.Tests/TraceApprovalSigningTests.cs`：签名验证、负载篡改、内容变更转 `Stale`、未登记密钥转 `Unverified`、无签名转 `Missing`、JSONL 存取往返、公钥被替换后旧记录失效、`keyId` 随公钥材料稳定。
- `tests/PolyPane.App.Tests/TraceExplorerViewModelTests.cs::Signing_an_approval_turns_a_declared_approval_into_a_verifiable_one`：新建文档时状态为 `Not signed`，签名后为 `Signed by …`，追加内容并重扫后变成 `Signed content changed after approval`，且私钥落在 `.polypane/trace/keys/local.pem`。

界面接线（本规格已实现）：

- DOCUMENT 面板生命周期区多一行状态文本与 `Sign approval` 按钮；第一次点击会创建项目密钥。
- `Approve` / `Release` 转换在项目已有密钥时自动签名，不需要第二次点击；没有密钥的项目行为不变（仍是声明式批准，状态显示 `Approval declared, not signed`）。
- 签名动作写审计 `document.sign`。

## 6. 迁移与兼容

- 已有项目：没有 `trust/` 与 `approvals/` 时一切照旧，只是状态显示 `Missing`。
- 已批准的文档补签：允许「为现有批准补签名」，负载用当前内容哈希，时间戳记为补签时刻，避免把历史时刻伪造成签署时刻。
- 数据结构只增不改：`polypane.approval/1` 的字段不可删改，新增字段必须同时提升 `schema`。

## 7. 留给 P2 / P3 的入口

- P2 的 anchor 文件引用 `approvals/` 中记录的哈希列表 + audit 链头，因此本规格要求记录**可排序、可枚举**（JSONL 按 `at` 追加）。
- P3 的 CI 校验读取同样的负载与信任库，不需要额外导出格式；CLI 只做「验证 + 退出码」。

---

## 8. P2 已落地：审计锚定

- `TraceAuditAnchors.CaptureAsync` 取当前 audit 末尾，生成 `polypane.anchor/1` 负载（`at`、`auditCount`、`auditHead`、`baselineId`、`baselineDigest`、`keyId`），有密钥时用同一把 P-256 密钥签名。
- 文件写在 `.polypane/trace/anchors/<时间>-<头8位>.json`，**需要提交进仓库**——锚定之所以有效，正是因为它在 Git 里。
- `TraceAnchorVerifier.Check` 只校验**被锚定的前缀**：之后继续追加是正常行为仍算 `Verified`；把日志重写或截断使前缀哈希对不上则为 `Broken`。其余状态：`Unsigned`（未签名但前缀一致）、`Unverified`（签名者密钥未登记）、`Invalid`（签名不符）、`Missing`（从未锚定）。
- 触发点：基线冻结成功后自动锚定，并把结果追加到 `BaselineStatusText`（`Audit chain anchored.` / `(unsigned)`）。

## 9. P3 已落地：CI 校验

- `TraceGate.RunAsync(root)` 只读地跑四类检查：audit 链完整、锚点前缀一致（`Broken`/`Invalid` 阻断，`Missing`/`Unsigned`/`Unverified` 仅告警）、已批准文档的签名（`Stale`/`Invalid` 阻断，`Missing`/`Unverified` 告警）、trace 缺口（有缺口即阻断）。
- `src/PolyPane.Verify` 是它的命令行外壳：`PolyPane.Verify [project-root] [--json]`，退出码 `0` 通过、`1` 有阻断项、`2` 无法运行。
- `.github/workflows/verify.yml` 为手动触发（`workflow_dispatch`）：本仓库是工具本身，不是一个带追踪数据的项目，所以不挂 push，避免每次提交都因缺少项目数据而红。
- 第 4 节的写入路径冲突检测已实现（`TraceWriteGuard` + 六处读-改-写传哈希）。

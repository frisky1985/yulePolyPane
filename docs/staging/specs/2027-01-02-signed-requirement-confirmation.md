# P0-1 — 签署化的需求确认

目标：把「记录里写着张工确认了 SYSR-001」升级为「能离线验证是持有某把密钥的人确认了这版内容」。
现状的唯一结构性缺陷是：`reqgen/*.json` 里的 `confirmedBy` 只是字符串，任何能改文件的人都能改写整条
记录、把 `documentHash` 一起换成新正文的哈希，链依旧自洽。签名把这条缝隙补上，判据只有一条：
**审核员拿到一个 clone，不联网、不问人，能否独立判定「这版需求确实被人确认过，且确认后没被改」。**

## 非目标

- 不做工具内 ACL、不做账号体系、不做服务器。身份来自本地密钥对，授权仍属流程。
- 不改无密钥项目的行为：没有 `local.pem` 的项目照旧是声明制确认，只是导出与界面明确标 `unsigned`。
- 不给需求文件本身加签名块（`polypane-doc` 的审批签名是另一条链，保持互不干扰）。

## 1. 复用既有签名设施，不新造轮子

| 复用 | 来源 |
| --- | --- |
| P-256 密钥、`keyId`（SPKI SHA-256 前 16 字节 Base64url） | `TraceSigningKey` |
| 信任库 `.polypane/trace/trust/keys/<keyId>.pem|.json` | `TraceApprovalStore` |
| 私钥 `.polypane/trace/keys/local.pem` | 同上 |
| 五态 `TraceSignatureStatus`（Missing/Verified/Stale/Unverified/Invalid） | `TraceSignatureStatus` |
| 规范化为单行 JSON、字段顺序即规范序 | `TraceApprovalClaims` 的同一套写法 |

同一把本地密钥同时签文档审批与需求确认，`keyId` 一致，信任库只需登记一次。

## 2. 确认负载

```json
{"schema":"polypane.reqgen-claim/1","requirementId":"SYSR-001","decision":"accepted","contentHash":"sha256:…","documentHash":"sha256:…","actor":"张工","at":"2027-01-02T08:30:00Z","sessionId":"…","model":"…","templateVersion":"…","turn":2,"keyId":"…"}
```

| 字段 | 含义 |
| --- | --- |
| `schema` | 负载版本，升级格式时换值，旧签名仍可验证 |
| `requirementId` | 规范化 id；与记录不一致即 `Invalid`（防止把 A 的签名挪到 B） |
| `decision` | `accepted` / `edited` / `rejected` |
| `contentHash` | 槽位哈希（`ReqGenWriter.ContentHash`），槽位任一改动即变 |
| `documentHash` | 落盘后正文 + `polypane` 块的哈希（排除 `polypane-doc`），确认后被改即 `Stale` |
| `actor` | 声明的人；与 `keyId` 的登记名不同时界面提示「声明人与签名者不同」 |
| `at` | UTC ISO-8601 |
| `sessionId`/`model`/`templateVersion`/`turn` | 溯源：这一版是第几轮、哪个模型、哪个模板产出的 |
| `keyId` | 签名密钥标识 |

签名值：ECDSA P-256 + SHA-256，DER 后 Base64，负载原样存进记录，验证时不重新序列化。

## 3. 记录格式只增不改

`polypane.reqgen/1` 增加可选字段：

```json
{"requirementId":"SYSR-001","…":"…","signature":{"payload":"{…}","signature":"MEUCIQ…"}}
```

- 无签名时该字段**不写出**（`JsonIgnoreCondition.WhenWritingNull`），旧文件解析结果不变。
- `ReqGenJson.Options` 的 `UnmappedMemberHandling.Disallow` 保留：未知字段仍然报错，证据不能被悄悄丢字段。

## 4. 写入路径：零摩擦自动签名

`ReqGenConfirmService.ConfirmAsync` 在写完记录前判断：

- 存在 `.polypane/trace/keys/local.pem` → 用同一把密钥签，`Result.SignatureStatus = Verified`；
- 没有密钥 → 记录不带签名，`SignatureStatus = Missing`，界面文案 `unsigned: no local signing key in this project`。
- 密钥文件存在但读不出来 / 签名异常 → 不阻断确认（确认本身是流程动作），但结果状态如实为
  `Invalid`，并把问题写进状态文本；绝不把「签了但签坏了」显示成已签署。

密钥创建仍只有一处：DOCUMENT 面板的 `Sign approval`（首次点击创建）。需求确认不隐式生成私钥。

## 5. 校验入口

```csharp
Task<ReqGenRecordCheckResult> ReqGenRecordCheck.VerifyAsync(string projectRoot, string requirementId)
```

判定顺序（顺序即语义）：无记录/无签名 → `Missing`；负载不可读或与记录不符 → `Invalid`；
`keyId` 未登记 → `Unverified`；签名不符 → `Invalid`；`documentHash` 与当前文件不同 → `Stale`；否则 `Verified`。

拒绝记录（`rejected`）不做 `documentHash` 比对：被驳回时没有写盘，比对标出的 `Stale` 是假警报。

## 6. 落地面

| 面 | 变化 |
| --- | --- |
| 闸门 | 新增 `reqgen.unsigned`（无签名）、`reqgen.untrusted`（`Unverified`/`Invalid`），默认 warning，可在 `gate.json` 提为 error；`Verified` 与 `Stale` 分别沿用无发现与 `reqgen.stale` |
| 导出 | 复核包的确认记录表与 `confirmations.csv` 增加 `Signature` 列（`verified`/`missing`/`stale`/`unverified`/`invalid`），manifest 的 `Confirmations.Sha256` 覆盖新列 |
| 确认面板 | 状态行追加签名状态；`ReqGenConfirmResult.SignatureStatus` 供窗口显示 |
| CLI | `PolyPane.Verify` 无需改动，新闸门规则自动进入阻断/告警 |

## 7. 验收

| 用例 | 断言 |
| --- | --- |
| 有密钥的确认 | 记录带 `signature`；`VerifyAsync` 返回 `Verified`；闸门无 `reqgen.unsigned`/`reqgen.untrusted` |
| 删掉 `signature` 字段 | `Missing`；闸门报 `reqgen.unsigned`，项目仍可被验证流程处理（不阻断默认） |
| 改签名一个字节 | `Invalid`；闸门 `reqgen.untrusted` |
| 改记录里 `documentHash` 一个字符 | `Invalid`（负载与记录不符） |
| 确认后改正文一个字节 | `Stale`；闸门 `reqgen.stale` |
| 用未登记密钥签 | `Unverified`；闸门 `reqgen.untrusted` |
| 把 A 的签名搬到 B 的记录 | `Invalid` |
| 导出 | HTML/XLSX/CSV 的确认表出现 `Signature` 列与对应值 |
| 无密钥项目 | 行为与升级前一致，仅多出 `unsigned` 告警 |

## 8. 未验证项（不做「已验证」声明）

- 真机 UI：SELECTED ITEM 区新增的 `REQUIREMENT CONFIRMATION` 块（状态行 + `Re-check` 按钮）在
  Windows/macOS 上的排版、截断与按钮位置未实机验收；headless 测试只证明属性与命令接线正确。
- 与 Git 签名的联动（`git commit -S`）不在本规格内，未做。
- 密钥轮换与多签名人共签（`threshold`）未做：当前一条记录一个签名，换密钥后旧记录靠旧公钥继续可验。

## 9. 落地清单

| 文件 | 变化 |
| --- | --- |
| `src/PolyPane.Core/Traceability/Ai/ReqGenConfirmationSignature.cs` | 新增：负载、签名器、五态校验、`ReqGenRecordCheck` |
| `src/PolyPane.Core/Traceability/Ai/ReqGenModel.cs` | `ReqGenRecord.Signature`（可空，null 不写出） |
| `src/PolyPane.Core/Traceability/Ai/ReqGenConfirmService.cs` | 有 `local.pem` 自动签名；结果带 `SignatureStatus`/`SignatureText` |
| `src/PolyPane.Core/Traceability/Ai/ReqGenGate.cs` | `reqgen.unsigned`/`reqgen.untrusted`；`ReqGenSignatureSummary` 统计 |
| `src/PolyPane.Core/Traceability/TraceGate.cs` | 报告携带 `RequirementSignatures` |
| `src/PolyPane.Core/Traceability/Ai/ReqGenExport.cs` | `Signature` 列、CSV 头、`signed` 统计 |
| `src/PolyPane.App/ViewModels/TraceExplorerViewModel.cs` | 选中条目时检查确认记录；`VerifyRequirementConfirmationCommand` |
| `src/PolyPane.App/Views/TraceExplorerView.axaml` | SELECTED ITEM 内的确认块（待真机验收） |
| `src/PolyPane.Verify/Program.cs` | 文本与 JSON 输出确认签名统计；`--requirement` 单条/多条复核 |
| `tests/PolyPane.Core.Tests/ReqGenSignatureTests.cs` | 9 个用例覆盖第 7 节验收表 |

## 10. 后续迭代：重新确认入口

`stale` 之后缺的是「怎么修」。新增一条不伪造证据的路径：

- `ReqGenSlotsReader`（`src/PolyPane.Core/Traceability/Ai/ReqGenSlotsReader.cs`）把需求 Markdown 读回槽位：`polypane` 块给 `kind`/`processes`/`owner`/`verification`/`links`，正文给标题、描述、验收准则、理由；没有 `polypane` 块或 id 不符则**拒绝**，不猜。
- `ReqGenConfirmRequest.DocumentReviewedInPlace`：记录只追加、文件不重写，`documentHash` 绑定当前字节；`ExpectedDocumentHash` 不匹配则抛 `ReqGenWriteConflictException`。
- 「同一决定」的重复判定加入正文哈希：正文改了就不是重复，必须追加新记录，否则旧的 `stale` 记录会一直是最新一条。
- 界面：确认块加 `Re-confirm` 按钮，走同一个 `RequirementReviewDialog`，复核人仍然要按接受。
- 验收：`tests/PolyPane.Core.Tests/ReqGenSlotsReaderTests.cs`（读回一致、拒绝无块/错 id、原地确认后 `Verified` 且字节不变、读取后改动被拒）；`TraceExplorerViewModelTests`（命令把磁盘槽位与哈希交给面板、非需求条目不可用）。面板按钮布局待真机验收。

## 11. 差异即入口：快照用 sidecar，不升 schema

结论：**不给 `polypane.reqgen/1` 加字段**。升到 `/2` 的代价是旧版读取器（`UnmappedMemberHandling.Disallow`）读不了新记录——审核员用旧包打不开新证据，属于单向决策，不值得为一个 diff 付。

做法（`src/PolyPane.Core/Traceability/Ai/ReqGenSnapshots.cs`）：

- 确认落盘后把正文写成 `.polypane/trace/reqgen/<ID>.<documentHash 前 16 位>.md`，提交进仓库。
- 文件名由记录里已有的 `documentHash` **推导**得出：知道哈希就能找到快照，不知道就是没有；记录字节不变，旧工具完全不受影响。
- 同一版本重复确认只写一次（`FileMode.CreateNew` + 已存在则跳过）；每个被确认过的版本各留一份，重新确认不覆盖历史。
- `ReqGenRecordCheck.DiffAsync`：读最新记录 → 找快照 → 用既有的 `TraceDocumentDiff` 比当前文件；没有快照返回 `null`（面板显示 `no snapshot of this version`），判定退回哈希比对，**不猜差异**。
- 拒绝不写快照（什么都没落盘），`DiffAsync` 返回 `null`。
- 界面：确认块在 `HasRequirementConfirmationDiff` 时显示等宽 diff（等宽字体 + 滚动，最多 40 行，超出标注剩余行数）。
- 验收：`tests/PolyPane.Core.Tests/ReqGenSnapshotTests.cs`（快照内容等于绑定文件、记录无新增字段、编辑后列出新增行且不误报删除、删快照后返回 null、重新确认保留两份、拒绝不写快照）；`TraceExplorerViewModelTests` 断言面板显示改动行。diff 区块布局待真机验收。

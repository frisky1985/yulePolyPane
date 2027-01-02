# 需求确认记录复核指南

- 适用对象：由 PolyPane 生成/确认的需求类条目（`StakeholderRequirement`、`SystemRequirement`、`SoftwareRequirement`、`HardwareRequirement`）
- 目标读者：外部审核员、ASPICE 接口人、项目质量负责人
- 关联规格：`docs/staging/specs/2027-01-01-ai-requirements-authoring.md`

本指南只描述**已经落盘**的证据形态与复核方法。工具不替审核员下结论：它只保证「谁在什么时候确认了哪一版文字」这件事可以被独立验证。

## 1. 证据在哪里

| 证据 | 位置 | 是否随仓库提交 |
| --- | --- | --- |
| 需求正文（含 `polypane` 条目块与 `polypane-doc` 文档块） | `requirements/<process>/<ID>.md` | 是 |
| 确认记录（一条决定一个文件，文件名按轮次排序） | `.polypane/trace/reqgen/<ID>/<NNNN>-<时间>-<决定>-<指纹8>.json` | 是 |
| 确认时的正文快照（文件名由记录的 `documentHash` 推导） | `.polypane/trace/reqgen/<ID>.<hash16>.md` | 是 |
| 签名公钥（`keyId` 由公钥算出，可核对） | `.polypane/trace/trust/keys/<keyId>.pem`、`.json` | 是 |
| 签名私钥（与文档审批共用一把） | `.polypane/trace/keys/local.pem` | **否，必须进 `.gitignore`**（创建密钥时自动补条目） |
| 审计链（`requirement.confirm` / `requirement.reject`，每条一个文件） | `.polypane/trace/audit/<序号10位>-<哈希8>.json`（旧项目仍读 `audit.jsonl`） | 是 |
| 闸门配置（可选，用于把 `reqgen.*` 提级为阻断项） | `.polypane/trace/gate.json` | 是 |
| 需求获取会话（工作过程，不是证据） | `.polypane/trace/reqgen/sessions/<sessionId>.json` | 默认否 |

会话文件缺失不影响复核：审核依赖的是记录与审计链，对话原文只留在本地。

## 2. 记录字段

| 字段 | 含义 |
| --- | --- |
| `schema` | 固定为 `polypane.reqgen/1`；不认识的版本按错误处理，绝不猜测 |
| `requirementId` / `process` | 需求标识与所属过程 |
| `sessionId` | 该需求来自哪次获取会话（手工录入时可能为空） |
| `model` | 模型标识；`manual` 表示人工填写槽位、没有模型参与 |
| `templateVersion` | 提示模板版本，例如 `requirement-elicitation/1` |
| `turns` | 会话中该候选出现的轮次 |
| `generatedBy` | `ai` 或 `manual`，与 `model` 互证 |
| `decisions[]` | 有序决定：`turn`、`decision`（`accepted`/`edited`/`rejected`）、`contentHash`、`by`、`at`、`reason` |
| `confirmedBy` / `confirmedAt` | 作出接受决定的人与时间；被驳回的版本为空 |
| `contentHash` | 确认人看到的**需求槽位内容**哈希 |
| `documentHash` | 确认人看到的**需求正文 + `polypane` 条目块**哈希（不含 `polypane-doc` 生命周期块），用于发现落盘后的正文改动 |
| `documentFileHash` | 落盘时整文哈希（含 `polypane-doc`），只用于写入前拒绝覆盖他人改动 |
| `links` | 父级条目；AI 只能建议，链接必须指向已存在的条目 |
| `signature` | 可选：`{"payload":"…","signature":"…"}`，负载为 `polypane.reqgen-claim/1`，ECDSA P-256 + SHA-256。项目没有本地密钥时该字段不写出 |

签名负载覆盖：`requirementId`、`decision`、`contentHash`、`documentHash`、`actor`、`at`、`sessionId`、`model`、`templateVersion`、`turn`、`keyId`。负载原样存储，复核时不再重新序列化，因此字段顺序变化会导致验证失败而不是悄悄通过。

## 3. 三个哈希的差别

- `contentHash`：把槽位（`id`、`kind`、`title`、`description`、`acceptance`、`verification`、`process`、`owner`、`links`、`rationale`）按固定顺序拼接后的 SHA-256。改动需求文字，它一定变；文件重排格式，它不变。
- `documentHash`：需求正文与 `polypane` 条目块的 SHA-256，**排除 `polypane-doc` 块**。可行性与否只看它：把文档从 `Draft` 提升为 `Approved`、或改 `polypane-doc` 的版本号，只动生命周期块，不会让确认失效——审批与确认是两件事。
- `documentFileHash`：文件字节的 SHA-256，包含 `polypane-doc`。它不用于判定确认有效性，只用于「写入前拒绝覆盖」：有人在你确认后又改了文件（哪怕只是审批状态），下次确认会中止并提示重扫。

判定：`documentHash` 与当前文件的 `documentHash`（同样排除 `polypane-doc`）相等 → 正文就是被确认的版本；不等 → 记录标记为 `reqgen.stale`。

## 4. 复核一条需求的步骤

1. 打开 `requirements/<process>/<ID>.md`，核对 `id`、`processes`、`owner`、`verification` 与标题。
2. 计算文件的 `documentHash`（正文 + `polypane` 条目块，排除 `polypane-doc`），与 `.polypane/trace/reqgen/<ID>.json` 中**最后一条**记录的 `documentHash` 比较。
3. 逐条看 `decisions`：出现 `rejected` 时必须带 `reason`；出现 `edited` 说明确认人改过正文或验收准则（`id`/`process`/`owner` 的改动按新建条目处理，不会改写旧记录）。
4. 确认 `confirmedBy` 是具名人员，且时间与审计链中对应的 `requirement.confirm` 条目一致。
5. 读 `model` 与 `templateVersion`：`manual` 说明没有模型参与；否则记录的是模型标识与模板版本，可用于判断历史可比性。
6. 看 `links`：为空表示尚未建立父级追溯；链接不会由模型自动创建。
7. 有 `signature` 时再验一次（无签名则跳过，记录标为未签署）：
   1. 用 `keyId` 找到 `.polypane/trace/trust/keys/<keyId>.pem`；找不到 → `unverified`（不是 `invalid`：可能是别人用未登记密钥签的）。
   2. 用该公钥验证 `signature` 对 `payload` 原文的 ECDSA P-256 签名；不符 → `invalid`。
   3. 读回 `payload`，确认 `requirementId`、`decision`、`contentHash`、`documentHash` 与记录一致；不一致 → `invalid`（有人把记录拼过）。
   4. `payload.documentHash` 与当前文件 `documentHash` 相等 → `verified`；不等 → `stale`。
8. 对照判定表：

| 现象 | 判定 |
| --- | --- |
| 有记录，最后一条 `accepted`/`edited`，`documentHash` 与文件一致 | 已确认，正文未变（`polypane-doc` 的审批状态变化不影响此项） |
| 同上，且签名验证通过 | 已签署确认（`verified`）：确认人之外的人无法在不被发现的情况下改写记录 |
| 同上，但记录没有 `signature` | 声明制确认：能证明「记录这么写」，不能证明「谁写的」（`reqgen.unsigned`） |
| 同上，但 `keyId` 不在信任库或签名不符 | 签名不可信（`reqgen.untrusted`），按未确认处理 |
| 有记录，但 `documentHash` 与文件不符 | 正文被改过（`reqgen.stale`），需要重新确认 |
| 最后一条 `rejected` | 当前磁盘文字不是被确认的版本（`reqgen.rejected`） |
| 没有任何记录 | 未经确认（`reqgen.missing`），不能作为过程证据 |
| 记录缺失且会话文件也没有 | 允许：会话默认不提交；但该需求仍视为未确认 |

### 重新确认被改过的需求

正文在确认后被改动时，记录会变成 `stale`。修正方式是**重新确认**，不是手改记录或补签：

1. 在 Trace 视图选中该需求，确认块显示 `Confirmation: Confirmed content changed after the confirmation`。
2. 点 `Re-confirm`：工具把磁盘上的正文读回槽位（`polypane` 块给 `kind`/`processes`/`owner`/`verification`/`links`，正文给标题、描述、验收准则、理由），并在同一个复核面板里显示出来给复核人看。
3. 复核人接受后追加一条新记录，`documentHash` 绑定**当前磁盘上的字节**，文件本身不被重写（人写的手工段落不会被规范化掉）。
4. 读取与接受之间文件又变了 → 直接中止并提示重扫，绝不把没人看过的文字记成已确认。

### 确认后改了什么

确认时会把正文存成 `<ID>.<documentHash 前 16 位>.md`。文件名**由记录里已有的 `documentHash` 推导**，所以记录格式没有新增字段——旧版工具读到新记录不会因为不认识的字段报错，只是看不到快照。

- 选中需求时，确认块在哈希不一致的情况下直接列出 `+` / `-` 行；这比只说 `stale` 有用得多，因为它回答「改了什么」。
- 每个被确认过的版本各留一份快照，重新确认不会覆盖旧版本。
- 记录早于本机制、没有快照时，块里写 `no snapshot of this version`，判定退回纯哈希比对——**不猜差异**。

## 5. 验证证据链

只读闸门（审计链、锚定、审批签名、追溯缺口，以及五条 `reqgen.*` 规则）：

```bash
dotnet run --project src/PolyPane.Verify -- <project-root>
# 机器可读
dotnet run --project src/PolyPane.Verify -- <project-root> --json
# 只查指定需求（退出码 0 表示每一条都验证通过）
dotnet run --project src/PolyPane.Verify -- <project-root> --requirement SYSR-001 --requirement SYSR-002
```

`--requirement` 的输出可以直接贴进审计记录：

```
PolyPane requirement check · /path/to/project
  SYSR-001  verified    Signed by 张工 (7f3a2c1d) · 2027-01-02T08:30:00Z
      record: .polypane/trace/reqgen/SYSR-001.json
```

退出码：`0` 无阻断项，`1` 有阻断项，`2` 检查无法执行。

文本输出会多打一行统计，例如：

```
  requirement confirmations: 3 verified · 0 unsigned · 0 untrusted · 0 stale · 0 rejected · 1 without a record
```

它存在的理由只有一个：「没有任何发现」有两种可能——检查过且没问题，或者根本没有可检查的东西。统计让这两者区分开，`--json` 里对应 `requirementSignatures`。

`reqgen.*` 五条规则默认全是 **warning**：`missing`（无记录）、`stale`（正文被改）、`rejected`（最后一条是驳回）、`unsigned`（有记录但没有签名）、`untrusted`（签名不可验或密钥未登记）。另有 `key.exposed`：私钥已被 git 跟踪时是 **error**（任何拿到仓库的人都能重造签名，此时所有 `verified` 都是假的），私钥存在但未被忽略时是 warning。要把「需求无确认记录」或「确认无法验证签名」升级为发布阻断项，在 `.polypane/trace/gate.json` 中显式声明：

```json
{
  "severity": {
    "reqgen.missing": "error",
    "reqgen.stale": "error",
    "reqgen.rejected": "error",
    "reqgen.unsigned": "error",
    "reqgen.untrusted": "error"
  }
}
```

审计链自检：`audit.jsonl` 每行都包含 `sequence`、`previousHash`、`hash`，任何改写、删除或插入都会让后续行校验失败，闸门报告 `audit.chain`。确认动作在链条断裂时会直接拒绝执行，不会污染链条。

## 6. 导出包里的位置

| 导出 | 位置 |
| --- | --- |
| HTML / DOCX / PDF | 「Requirement confirmation records」小节：统计句 + 逐条表格（需求、决定、确认人、时间、模型、模板、内容哈希、文件哈希、决定数、签名、说明） |
| XLSX | `Confirmations` 工作表 |
| ReqIF | XML 不变；旁挂 `confirmations.csv`（同样的列，含 `signature`），manifest 里有统计与哈希 |
| 所有包的 `manifest.json` | `confirmations` 字段：`requirements`、`confirmed`、`rejected`、`missing`、`signed`、`sha256`（表格内容的哈希，说明导出时包含的是哪一版记录） |

签名列取 `verified` / `missing` / `stale` / `unverified` / `invalid`，是**导出时**重新验证的结果，不是记录里的自述。

没有记录的需求会在表里显式列成 `no record`，不会被省略——审核员应当看到「缺失」，而不是从更短的表里推断缺失。

## 7. 明确的局限

1. 签名证明「持有这把私钥的人确认了这版内容」，不证明现实身份：私钥泄露等同于身份被借用。私钥必须在 `.gitignore` 内，且不随仓库分发。
2. 没有本地密钥的项目仍是声明制：记录可被整体重写而不被发现，闸门只能报 `reqgen.unsigned`。
3. 记录不含提示词原文与完整对话，只留模板版本、模型、轮次与哈希；对话正文留在本地会话文件里。
4. 导出在**导出时**读取记录，而基线冻结的是需求文本；两者的关系由 `manifest.json` 中的 `confirmations.sha256` 说明。
5. 记录本身不被基线哈希覆盖；把记录纳入基线是后续里程碑的事，当前以闸门规则 + 审计链兜底。
6. 删除整条记录只会留下 `reqgen.missing`，签名无法证明「曾经存在过」；要发现删除，依赖审计链与锚点。
7. 私钥一旦被提交，本指南里的「已验证」全部失效——签名只能证明「持有该私钥的人」，而私钥已经公开。`key.exposed` 就是为了把这件事变成阻断项，而不是靠人记得。

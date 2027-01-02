# PolyPane

把分散在 Markdown 里的需求、设计、代码与测试连成可查的追溯链路，并让「谁在什么时候确认了哪一版文字、之后有没有被改过」这件事可以被**离线独立复核**。

桌面应用（Windows / macOS），证据全部落在项目目录里，不需要服务端、不需要联网就能验证。

## 它解决什么问题

| 常见做法 | 问题 | PolyPane 的做法 |
| --- | --- | --- |
| 追溯矩阵靠人手工维护 | 迟早与文件不一致，评审前才被发现 | 从 Markdown 扫描生成，直接列出缺口与可疑链接 |
| 「他已确认」只是文件里的一行字 | 内部人可改，外部审核员无法判断真伪 | 确认记录带签名，审核员用仓库里的公钥离线验签 |
| 需求改过但没人知道改了哪 | 只能看到「现在是什么」，看不到「确认时是什么」 | 确认时留正文快照，改动后直接列出 `+`/`-` 差异 |

## 能做什么

- **追溯浏览**：扫描项目得到 Processes 树（追溯条目 + 托管文档），选中即看正文、链接、缺口。
- **需求获取与确认**：`+ Req` 起一个会话，由模型或人工填槽，**逐条**确认后才会写盘；驳回必须写理由。未确认的候选永远不进项目。
- **可复核的证据链**：确认记录（`polypane.reqgen/1`）、正文快照、签名、审计链与审计锚，全部随仓库提交。
- **闸门进 CI**：`PolyPane.Verify` 检查审计链、锚、签名、追溯缺口与确认记录，退出码 `0` 干净 / `1` 有阻断项 / `2` 无法执行。
- **Git 集成**：提交前跑闸门，按选中路径提交，不顺手带走工作区其他改动。
- **事件中转**（可选）：`PolyPane.Relay` 接收 Feishu / GitLab webhook 写入项目，属于需要自行部署的独立组件。

**不适合**：作为受监管项目（ASPICE / ISO 26262 / IEC 62304）的**唯一**批准记录系统。缺访问控制、并发治理与机构级身份绑定，详见 [`docs/assessments/`](docs/assessments/)。

## 五步上手

1. **拿到程序**：Release 里的 `PolyPane-<ver>-win-x64-portable.zip`（Windows，解压即用）或 `PolyPane-<ver>-macos-*.zip`（macOS，先按包内 `README-macos.txt` 放行）。
2. **打开项目**：指向一个按模块组织 Markdown 的仓库，`examples/aspice-traceability` 是可直接打开的样例。
3. **看链路**：左侧 Processes 树点条目，右侧 SELECTED ITEM 显示正文、流程、链接与缺口。
4. **确认一条需求**：`+ Req` 起会话 → 候选列表逐条复核 → accept / edit then accept / reject（驳回须写理由）。确认后才写入 `requirements/<module>/<ID>.md`。
5. **复核它**：选中该需求，`REQUIREMENT CONFIRMATION` 块里点 `Re-check`；或在 CI 里跑

   ```bash
   PolyPane.Verify <project-root> --requirement SYS-REQ-0042
   ```

   退出码只在签名验证通过时为 `0`。

- **合并**：证据文件（`audit/`、`reqgen/`、`approvals/`、`anchors/`）写盘时会自动写入 `.gitattributes`，标记为不可按行合并——两个分支各自确认时，Git 会要求人来决定，而不是拼出一份谁都没写过的历史；链上出现两条历史会被 `Verify` 判为分叉。

## 证据在哪里

| 证据 | 位置 | 是否随仓库提交 |
| --- | --- | --- |
| 需求正文（含 `polypane` 条目块） | `requirements/<module>/<ID>.md` | 是 |
| 确认记录（一条决定一个文件） | `.polypane/trace/reqgen/<ID>/<NNNN>-<时间>-<决定>-<指纹8>.json` | 是 |
| 确认时的正文快照 | `.polypane/trace/reqgen/<ID>.<hash16>.md` | 是 |
| 公钥（`keyId` 由公钥算出） | `.polypane/trace/trust/keys/<keyId>.pem` | 是 |
| 签名私钥 | `.polypane/trace/keys/local.pem` | **否**，创建密钥时自动补进 `.gitignore`；被 git 跟踪时闸门直接报错 |
| 审计链（每条一个文件）与审计锚 | `.polypane/trace/audit/<序号>-<哈希8>.json`、`.polypane/trace/anchors/` | 是 |

复核方法、字段含义与判定规则见 [docs/requirement-confirmation.md](docs/requirement-confirmation.md)。

## 平台与已知限制

- **Windows**：包未做代码签名，首次运行会有 SmartScreen「未知发布者」提示，选择「更多信息 → 仍要运行」。
- **macOS**：由 Linux 交叉编译，ad-hoc 签名、**未公证**，且尚未在 macOS 实机启动验证。首次打开需按包内 `README-macos.txt` 放行（`xattr -dr com.apple.quarantine`，或右键 → 打开）；被判「已损坏」时用 `codesign --force --deep --sign - PolyPane.app` 重新签名。
- **身份**：签名密钥是本地生成的 P-256 密钥，能证明「同一把密钥确认过这些内容」，不等同于机构身份认证（无 CA、无 SSO）。
- **并发**：同一项目内的写入已串行化（冲突会报出持有者，面板提供一键重试，可用 `.polypane/trace/lock.json` 调整等待时长）；跨机共享目录（SMB/NFS）上的锁语义不保证，仍需靠 Git 策略兜底。
- **AI**：会话面板可接入模型；未配置或调用失败时明确降级到手工填槽，不会伪装成「AI 已给出草稿」，也不发送全仓内容。

## 从源码构建

需要 .NET 10 SDK。

```bash
dotnet test PolyPane.slnx -c Release    # Core + App 测试
dotnet build PolyPane.slnx -c Release   # 要求 0 警告
dotnet publish src/PolyPane.App/PolyPane.App.csproj -c Release -r win-x64 \
  --self-contained true -p:PublishSingleFile=false -o out/portable
```

仓库结构：`src/PolyPane.App`（桌面前端）、`src/PolyPane.Core`（领域与证据链）、`src/PolyPane.Verify`（CI 闸门 CLI）、`src/PolyPane.Relay` / `src/PolyPane.Server`（可选部署组件）、`tests/`、`docs/`。

## 文档

- [docs/ROADMAP.md](docs/ROADMAP.md) —— 路线图与已交付范围
- [docs/requirement-confirmation.md](docs/requirement-confirmation.md) —— 审核员复核指南
- [docs/assessments/](docs/assessments/) —— 工程就绪度与可用性评估（含结论与未满足项）
- `docs/staging/specs/` —— 逐项技术规格与验收标准

## 许可

**保留所有权利，仅供授权评估使用。** 本仓库未采用开源许可证：未经作者书面许可，不得复制、修改、分发或用于商业用途。

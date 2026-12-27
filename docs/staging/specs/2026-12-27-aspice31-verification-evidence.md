# ASPICE 3.1 验证执行证据（P2）

- 版本：v2.26.0
- 关联：[ASPICE 路线图](../../.trae/documents/aspice31-compliance-document-roadmap-2026-12-27.md) §4.3
- 前置：[P1 文档生命周期](2026-12-27-aspice31-document-lifecycle.md)

## 1. 目标

把“声明的测试结果”和“某次实际执行的观察结果”分开：

- 观察结果只从导入文件进入，不修改 trace item 的 `result` 属性。
- 导入必须经过预览、差异、确认；同一 RunId 内容不同时不覆盖。
- 附件缺失、大小不一致、SHA-256 不一致必须显式报告。
- 冻结基线保存所引用的执行批次与附件哈希，基线完整性校验覆盖这些数据。
- Coverage、四种导出和 manifest 同时呈现 Declared 与 Latest observed。

## 2. 模型与存储

`TraceVerificationRun` 字段：

- `runId`、`testId`
- `build`、`commit`、`environment`
- `executedAt`、`executedBy`
- `result`：`Pass / Fail / Blocked / NotRun`
- `source`
- `attachmentPath`、`attachmentMediaType`、`attachmentSize`、`attachmentSha256`

存储：`.polypane/trace/verification-runs.json`，写入使用临时文件替换。读取失败返回空目录与明确 problem，不静默丢弃。

## 3. 校验

`TraceVerificationRunValidator` 检查：

- 必填 run id、test id、executor、执行时间。
- 附件路径必须位于项目目录内，拒绝绝对路径与 `..` 逃逸。
- 文件不存在、大小不等于记录值、SHA-256 不等于记录值分别给出 `attachment-missing`、`attachment-size-mismatch`、`attachment-hash-mismatch`。
- 只给大小或哈希、不给路径视为不完整。

异常不阻止导入或冻结，但会随 run 一起进入 Coverage 与导出；工具不判断“通过/失败”之外的业务结论。

## 4. 导入流程

`TraceVerificationRunImport.Preview` 接受数组或 `{ "runs": [...] }`：

- `Added`：新 RunId。
- `Unchanged`：内容完全相同。
- `Conflict`：同 RunId 内容不同，保留库中值。
- `Problems`：非法 JSON、重复 RunId。

`Apply` 只写入 Added/Updated；UI 在用户点击 Confirm 后才保存。导入不会写入 item 属性，也不产生“测试通过”结论。

## 5. 基线

`TraceBaseline` 新增 `VerificationRuns` 与 `VerificationRunsSha256`：

- 新基线内容哈希包含 runs 哈希；旧基线字段为空时哈希算法保持原样。
- `Verify` 校验 runs 哈希；篡改 run 列表会被发现。
- 复算与基线完整性校验不读取当前 `verification-runs.json`。

## 6. 展示与导出

- Coverage 行显示 `Latest observed`，无观察时显示 `not observed`；附件异常追加 `anomaly`。
- 新增 `OBSERVED VERIFICATION` 区：run 数量、最新观察测试数、异常数、导入预览/确认、每测试 Declared 与 Latest observed。
- HTML/DOCX/XLSX/PDF 新增 Observed verification 表；manifest 新增 `verification.runs/observedTests/anomalies/sha256`。
- 所有文案避免“合规”“通过率”或自动批准。

## 7. 验收

1. 导入预览覆盖 Added/Unchanged/Conflict/重复 id/非法 JSON；冲突不覆盖。
2. 附件缺失、大小与哈希篡改、路径逃逸均被报告。
3. Ledger 以执行时间选最新 run；未知 test id 进入对照表并标记 `unknown test`。
4. 基线冻结 runs，篡改后 `Verify` 失败；旧基线仍可验证。
5. 四种导出与 manifest 的 runs 计数一致，Declared 与 observed 不混淆。
6. 全量测试、零警告构建、真实 Avalonia 渲染覆盖 1500×900 与 960×620。

## 8. 正式文档发布（已完成）

- Core 与 App 统一使用 Markdig 1.8.0 和 `UsePipeTables`；`TraceMarkdownPublication` 输出标题、段落、表格、列表、代码、引用和图片块，`polypane`/`polypane-doc` 不进入正式正文。
- `TracePublicationModel` 统一 HTML/DOCX/PDF 的封面元数据、章节、结构化表格和声明 `file:line` 附录；XLSX 继续保留逐行 Source Markdown 供审计。
- DOCX 使用命名标题/正文/表格/代码/引用样式、编号定义、封面 logo、页眉页脚、PAGE/NUMPAGES 域及禁止跨页拆分的表格行。PDF 使用纵向封面与正文页、横向宽表/矩阵页和连续页码，并关闭标准连字以保证搜索/复制文本完整；HTML 内嵌同源内容。
- `OrganizationTemplate.Publication` 只提供 CoverTitle、LogoPath、DocumentNumberPrefix、Version。基线 id、source revision、审批摘要和发布日期始终来自冻结包；本地 PNG/JPEG 限制在项目目录内，外部或无效图片只显示引用，不联网下载。
- 自动化覆盖正式块、图片部件、模板事实隔离、目录逃逸、声明定位、PDF 页面文本/方向/图片及 DOCX OpenXML 重读。
- 真实验收使用 LibreOffice 26.8.3.1 重开 DOCX 并转为 PDF，再以 Poppler/PdfPig 解析和渲染。原始 PDF 为 23 页，最终 DOCX 渲染为 38 页；封面、矩阵、正文图片、声明附录和页码均经页面检查。矩阵续页从完整行开始，页脚显示 `Page 1 / 38`。

## 9. 仍待完成

- GitLab pipeline 直接拉取：当前只支持本地 JSON 导入；GitLab 连接器已有同步能力，但执行批次拉取仍需专用映射。

# 文档块内就地编辑（P0）

- 版本：v2.33.0（目标）
- 前置：v1.6.0 的 Source 模式编辑、`SupDocumentEditor` 的定点重写、`AiProposal` 的整篇 hash 守卫
- 关联：[路线图](../../ROADMAP.md)、[Document Galaxy](2026-12-29-document-galaxy.md)

## 1. 目标

在 DOCUMENT 面板的 Rendered 视图里，双击一个排版好的**段落 / 标题 / 列表项 / 引用段落**，就在原位出现编辑器；保存时只替换这一块在 Markdown 中的源文本范围，其余字节保持不变。它向 DOORS 的使用习惯靠拢（在文档正文里直接改要求），同时继续把 Markdown 文件当作唯一事实来源。

- 无破坏性改动：不改文档模型、不改 `polypane-doc` fenced 块、不改 Source 模式、不改 AI 提案 / 基线 / 导出链路。
- 每次保存前做三重守卫：块与源文本仍逐字一致、文件指纹与加载时一致、替换文本非空。
- 保存成功后原子写入（保留 BOM 与换行风格）→ 重扫项目 → 重新加载文档 → 记审计 `document.edit`。

## 2. 非目标（P0 不做）

- 不新增 / 删除块、不新增 / 删除表格行、不改条目标题或属性字段。
- 不编辑表格单元格、fenced 代码块、`polypane-doc` JSON、setext 标题（`===` / `---` 下划线式）。
- 不做行内富文本工具栏（粗体 / 斜体按钮）、不插入图片；这些属于 P2（WebView + 富文本内核）。
- 不改变 Source 模式的整篇编辑器行为，也不合并两种编辑入口。

## 3. 数据模型（Core）

| 类型 | 字段 | 说明 |
| --- | --- | --- |
| `MarkdownBlock` | `Start` | 块在文档中的起始字符下标 |
| | `Length` | 块源文本长度（不含尾部空行） |
| | `StartLine` | 1 起算的起始行号，用于提示与审计 |
| | `Kind` | `heading` / `paragraph` / `list` / `quote` |
| | `Text` | 块的原始 Markdown 文本，编辑器初值 |
| `MarkdownDiffLine` | `Kind` | `Context` / `Added` / `Removed` |
| | `Text` | 行内容 |
| | `Prefix` | `" "` / `"+"` / `"-"`，供预览显示 |

`MarkdownBlockEditor` 静态类：

- `ReadBlocks(markdown)`：用与渲染一致的管道（`UsePipeTables`）解析**原始** Markdown（不做 `[[ID]]` 重写），只收集可编辑的正文档；返回按源顺序排列的块列表。
- `ReplaceBlock(markdown, block, text)`：校验 `markdown` 在 `[Start, Start+Length)` 的片段与 `block.Text` 完全相同，然后只替换这一段；空文本或空白文本抛 `InvalidOperationException`。
- `Diff(original, updated)`：按行做 LCS，输出带前缀的差异行；任一侧超过 400 行时退化为「全删 + 全加」，避免预览卡顿。

`TraceMarkdownDraft.Fingerprint(text)`：对归一化（`\n`）后的文本取 SHA-256 十六进制，用于「文件是否被外部改动」的判断。

## 4. 判定规则

1. 只有 `HeadingBlock`（ATX，首字符为 `#`）与 `ParagraphBlock`（顶层、列表项内、引用内）可编辑；表格单元、fenced 代码、主题分隔线一律跳过。
2. 块的源范围取 Markdig 的 `Span`（闭区间），因此编辑不会吞掉块之间的空行，也不会改写相邻块。
3. 列表项段落只替换段落自身的范围，列表符号 `-` / `1.` 与缩进保持在文件里，不出现在编辑器初值中。
4. 同一行有多个可编辑块时（例如表格），不进 P0；块按 `StartLine` 建立「行 → 块」索引，重复键直接跳过，宁可不可编辑也不误替换。
5. `[[ID]]` 引用在编辑器里显示为原始写法，保存后由既有 `TraceMarkdownRewriter` 在渲染时还原为链接。

## 5. 视图与交互

- Rendered 视图下，可编辑块包一层透明 `Border`；悬停显示「Double-click to edit this paragraph」，双击进入编辑。
- 内联编辑器：多行 `TextBox`（等宽 11px，`AcceptsReturn`），下方是差异预览（`+` / `-` 前缀、等宽 10px、限高滚动），再下方是 `Save` / `Cancel` 与状态文案。
- `Save` 由 `TraceExplorerViewModel.SaveBlockAsync` 执行：不可写路径、Source 模式有未保存草稿、块过期、文件被外部改动、文本为空，都以行内错误文案返回并保持编辑器打开。成功后视图随 `DocumentMarkdown` 变化整体重绘。
- `Cancel` 与 `Esc` 放弃草稿，恢复原渲染块，不触碰文件。
- DOCUMENT 面板新增一行状态文案（`DocumentBlockStatus`），显示保存结果、冲突或错误原因；Rendered 模式增加一句可编辑提示，避免功能不可发现。

## 6. 一致性

- 保存复用既有 `ReadTextAsync` / `WriteMarkdownAsync`：临时文件 + 原子替换，BOM 与换行风格沿用加载时的值。
- 保存成功后调用 `ScanAsync` 与 `LoadDocumentAsync`，与 Source 模式保存后的行为一致：布局、基线、影响分析随之刷新。
- 审计新增 `TraceAuditActions.DocumentEdit = "document.edit"`，详情记录文件名与块起始行。

## 7. 测试

- Core：段落 / 标题 / 列表项 / 引用的范围与原文正确；fenced、表格、setext 标题不出现；同文本替换得到完全相同的字符串（no-op 往返）；替换只影响目标范围（前缀后缀逐字相同）；CRLF 文档经 `ApplyNewline` 往返后换行风格不变；过期块与空文本抛异常；指纹对 CRLF/LF 等价、对内容变化敏感；`Diff` 对相同文本为空、对单行修改给出 `-`/`+`。
- App：渲染视图在选中条目后加载文档；`SaveBlockAsync` 在文件被外部改动时拒绝写入并保留原文件；正常路径写入后文件只变目标块、审计出现 `document.edit`；Source 模式有未保存草稿时拒绝块编辑。

## 8. 发布门槛

- 先 `dotnet test PolyPane.slnx -c Release`（611 + 新增用例全绿），再 `dotnet build PolyPane.slnx -c Release`，0 警告。
- 界面改动给渲染证据：单文件 HTML 同构 demo + Chromium 截图，发布说明写明为同构渲染证据，不是桌面实测。
- 用户未要求发布时不执行 ship。

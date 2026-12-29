# 文档模块视图（Module，P1）

- 版本：v2.33.0（目标）
- 前置：P0 的块内编辑（`MarkdownBlockEditor`）、`TraceAttributeEditor` / `SupDocumentEditor` 的定点重写
- 关联：[路线图](../../ROADMAP.md)、[块内就地编辑](2026-12-29-document-block-editing.md)

## 1. 目标

DOCUMENT 面板新增 `Module` 模式：把当前文件当成 DOORS 意义上的模块，按源文件顺序列出其中的**标题、条目和受控文档**，让用户在一个表里看全这份文件的对象、跳转并就地改名。

- 行序 = 源文件行号，和 Markdown 文件完全一致。
- 标题行（`H1`…`H6`）点击后回到 Rendered 并聚焦该标题，作为文件大纲。
- 条目行显示 ID、标题、`status` / `result`；点击选中该条目，沿用既有追溯联动。
- 文档行显示 ID、标题、版本与状态；点击打开该受控文档。
- 条目与文档的标题可双击改名，只重写对应 fenced 块的 JSON；标题行为只读导航。

## 2. 非目标

- 不新增 / 删除对象，不拖拽排序，不改标题层级。
- 不做属性网格（owner / status / result 的批量编辑仍走既有属性表单与 ITEMS 表）。
- 不新增筛选与保存视图：那是 ITEMS 表已有的能力，本视图不复制。
- 不改变 Rendered / Source / Edit 三种既有模式的任何行为。

## 3. 数据模型

| 类型 | 字段 | 说明 |
| --- | --- | --- |
| `DocumentViewMode` | `Rendered` / `Module` / `Source` | DOCUMENT 面板模式；`IsRenderedDocument` / `IsModuleDocument` / `IsSourceDocument` 由它派生 |
| `MarkdownHeading` | `Line` / `Level` / `Text` | Core 解析出的 ATX 标题，去掉 `#` 标记；setext 标题不参与 |
| `DocumentModuleRowKind` | `Heading` / `Item` / `Document` | 行类型 |
| `DocumentModuleRowViewModel` | `Line` / `Label` / `Title` / `Detail` | `Label` 为 `H1` 或对象 ID；`Detail` 为状态、结果或版本 |
| | `IsSelected` / `IsEditing` / `DraftTitle` / `EditStatus` | 行内编辑状态 |
| | `NavigateCommand` / `SaveEditCommand` / `CancelEditCommand` | 导航与改名 |

行由扫描结果投影：标题来自 `MarkdownBlockEditor.ReadHeadings`，条目来自 `_tableSource`（`TraceTableRow`），文档来自 `_documents`，三者按 `Source.Line` 合并排序。同一行有多类对象时按 `Heading` → `Item` → `Document` 稳定排序。

## 4. 改名规则

1. 条目：`TraceNodeEditor.SetTitle(markdown, id, title)`，只把 `title` 写回匹配 `id` 的 `polypane` 块；其余字段、顺序、缩进风格不变。
2. 文档：`SupDocumentEditor.SetFields(markdown, id, { title })`，只重写匹配 `polypane-doc` 块。
3. 三重守卫：Source 模式有未保存草稿 → 拒绝；文件 SHA-256 指纹与加载时不一致 → 拒绝；标题为空 → 拒绝；标题与现值相同 → 不写文件。
4. 成功后原子写入 → 重扫 → 重新加载 DOCUMENT → 行重建 → 审计 `document.edit`（详情 `"<ID> · title"`）。

## 5. 视图

- 模式条变为 `Rendered / Module / Source / Edit`，`Module` 绑定 `IsModuleDocument`。
- 表头 `LINE / OBJECT / TITLE / STATE`，列宽 `38 / 132 / * / 108`；标题列自适应换行。
- 行内编辑只展开标题列：`TextBox` + `Save` / `Cancel` + 行内错误文案；同一时刻只有一行可编辑。
- 底部摘要：`N object(s) · double-click an item or document title to rename it.`；空文件给出 `No headings, items or documents were found in this file.`
- 面板状态行（`DocumentBlockStatus`）继续显示保存结果与冲突原因。

## 6. 测试

- Core：`SetTitle` 只改标题、其它字节不变；同值返回原串；空标题 / 未知 ID 抛异常；CRLF 与多行 JSON 风格保持；`ReadHeadings` 忽略 setext 与代码围栏。
- App：行序为 `Heading → Item → Document` 且标签正确；标题行导航回到 Rendered 并聚焦行号；条目改名后文件只变该块、图模型与行同步更新、审计出现 `document.edit`；文档改名走文档编辑器且条目块不变。

## 7. 发布门槛

- `dotnet test PolyPane.slnx -c Release`（633 例）与 `dotnet build PolyPane.slnx -c Release` 0 警告。
- 布局改动需渲染证据：单文件 HTML 同构 demo + Chromium 截图（`artifacts/module-view/`），发布说明写明为同构证据，不是桌面实测；真实桌面验证前不发布。

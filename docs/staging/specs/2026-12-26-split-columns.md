# 左右分栏与可调栏宽

- 版本：v2.22.0（候选，待真实渲染验证后发布）
- 原型：本地单页原型（对照用，不入库）
- 关联：[滚动预算](2026-12-26-scroll-budget.md)（v2.21.0，已回滚）

## 1. 与已回滚方案的区别

| 项 | v2.21.0（已回滚） | 本次 |
| --- | --- | --- |
| V-model | 判定卡可收起 | **完整保留**，440 画布不动、不收起、不缩放 |
| 卡片位置 | 不变 | 不变（利用文件原有顺序，仅改外层骨架） |
| 栏宽 | 固定 | `GridSplitter` 拖拽，左 ≥420 / 右 ≥340 |
| 嵌套限高 | 删除 13 处 | **全部保留**，不引入新变量 |
| 验证 | 仅结构推算 | 构建 + 实例化冒烟 + 候选包实测后才发布 |

## 2. 结构

最外层由页面级 `ScrollViewer` 改为三行 Grid：头部条（摘要/下一步/导入）`Auto`、内容 `*`、空状态 `Auto`。

内容区改为三列：

| 列 | 内容 | 宽度 |
| --- | --- | --- |
| 0 | `ScrollViewer`：PROCESS ASSURANCE（V-model 完整）→ Items 表 → COVERAGE → CONNECT | 初始 560，最小 420 |
| 1 | `GridSplitter` | 8 |
| 2 | `ScrollViewer`：SELECTED ITEM → ATTRIBUTES → DOCUMENT → AUTHORING / DELIVER → ACTIVITY → GLOSSARY | `*`，最小 340 |

为与已确认的原型一致，SELECTED ITEM / ATTRIBUTES / DOCUMENT 三个连续卡片块（426 行）整体移到右列顶部，纯文本位置移动，卡片内容未改。

关键点：内容区行高为 `*` 且不再被 `ScrollViewer` 包裹，因此两列各自滚动，页面不整体滚动。左右两列沿用文件里原有的相邻卡片块，只改外层标签，没有搬动卡片，降低回归面。

## 3. 栏宽

- 两列改为星号比例列：`38* / 8 / 62*`，左最小 420、右最小 340。
- `GridSplitter` 原生拖拽，无自定义指针逻辑。
- **记住栏宽**：拖拽完成后把 `左栏实宽 / (左+右)` 写回 `TraceExplorerViewModel.SplitRatio`，视图加载时按该比例恢复；`MainWindowViewModel` 在 `ApplyAdditionalSettings` / `CaptureAdditionalSettings` 中读写 `AppSettings.TraceSplitRatio`，与前三个分栏比例的既有做法一致。
- 比例夹在 `0.29–0.76`，NaN 回落 `0.38`，避免极小窗口下把某一列挤没。

## 4. 验证边界

- `dotnet test`：481 全绿（Core 470 + App 11）；`dotnet build`：0 警告。
- `Explorer_view_constructs_and_shows_headlessly` 增加 `GridSplitter` 存在断言，证明新骨架可实例化。
- 结构自检：左栏含判定/清单/覆盖/连接，右栏含选中条目/创作/术语，页面级 `ScrollViewer` 计数为 0。
- headless 环境不执行真实布局，**不能**据此宣称视觉效果已验证；发布前需候选包实测。

## 5. 候选包验收清单

1. 默认 1500×900：主窗口不再出现整页滚动条，滚动只发生在左右两列内部。
2. V-model 11 站点完整、无重叠、无压缩。
3. 拖动分隔条：左栏不窄于 420、右栏不窄于 340，表格与详情内容不被清空。
4. 最小窗口 960×620 下不出现控件错位或无法操作。

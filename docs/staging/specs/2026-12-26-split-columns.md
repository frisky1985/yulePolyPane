# 左右分栏与可调栏宽

- 版本：v2.22.0（已发布）；v2.23.0 扩展见第 6 节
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

## 6. v2.23.0：V-model 窄栏可见、折叠与缩放

### 问题与约束

v2.22.0 在视口低于 900 px 时把 `ShowVCanvas` 设为 false，并显示「The panel is too narrow for the V canvas」提示。分栏后左栏可接近 420 px 最小值，因此点击 V model 会看到提示而不是图。v2.23.0 要求始终保留 11 个站点、5 对验证关系和原有 V 形，不裁剪、不简化。

### 行为

- `ApplyLayout` 以 `max(viewport, 900)` 计算基准几何；视口只决定可见区域，不足部分由 V-model 自己的 `ScrollViewer` 横向滚动。
- 删除 App 层 `UseGridFallback` / `ShowFallbackNotice` 及提示卡片；Core 纯几何类型不改。
- Fold/Unfold 默认展开。Fold 只隐藏画布与工具条并显示动态摘要，Unfold 保留缩放、站点坐标和选择数据。
- Zoom In/Out 为 50%–200%、10% 步进，Reset 为 100%，画布内 Ctrl+滚轮使用相同夹取逻辑。
- 缩放通过 `ScaleTransform` 与显示尺寸绑定实现；基准布局不随缩放重建。显示宽度为 `VCanvasWidth × VModelZoom`，显示高度为 `440 × VModelZoom`。

### 改前 / 改后证据

- 改前回归：560 px 视口调用 `SetViewport` 后 `ShowVCanvas=false`；新增测试以此失败证明原问题。
- 改后自动化：同一条件为 true，基准画布 900×440；110% 为 990×484，50% 为 450×220，200% 为 1800×880；缩放前后站点坐标逐项一致。
- 真实渲染：Linux Xvfb 中运行实际 Avalonia 窗口（1280×720，左栏约 420 px），内置 demo 扫描 12 条目。逐张检查 100%、110%、50%、Fold、Unfold、Reset、Ctrl+滚轮 110%/200% 截图。
- 200% 时左栏底部出现 V-model 横向滚动条，拖动后可查看右侧站点，右栏保持原位。50% → Fold → Unfold 后仍为 50%，Reset 回到 100%。
- 验收截图保存在发布前验证记录 `artifacts/vmodel-product-validation/`（本地证据，不作为产品运行依赖）。

### 验证边界

`dotnet test` 486 全绿（Core 470 + App 16），`dotnet build` 0 警告、0 错误。视觉证据来自 Linux Xvfb 的真实 Avalonia 渲染，不是 headless 冒烟；Windows x64 包已构建，但未在 Windows 上启动。

# 文档类型星系图谱（Galaxy）

- 版本：v2.32.0（目标）
- 前置：v2.28.0 的 Graph 视图（`TraceKnowledgeGraph`）、v2.29.0 的文档 `kind`
- 关联：[路线图](../../ROADMAP.md)、[追溯图](2026-12-28-trace-graph.md)、[知识库视图](2026-12-28-wiki-knowledge-base.md)

## 1. 目标

在 Process Assurance 里新增 Galaxy 视图：同一张追溯图上，按**类型**把条目与受控文档聚成簇，回答“这个项目各类工作产物分别有多少、哪些类型最缺证据”。它和现有 Graph（按 ASPICE 进程泳道）并列存在，用户按习惯自选，不替换任何既有视图。

- 类型轴复用既有字段，不新增文档字段：条目按 `TraceNodeKind`，文档按 `kind`（`requirement` / `wiki`）。
- 每个簇是一个圆角气泡，带类型名与节点数；画布中央是一个 hub 节点，hub 到各簇心用浅色虚线相连。
- 顶部类型 chip：`All (总数)` + 每类 `类型名 (数量)`，点击切换该类型的显示。
- 画布支持缩放、拖动、适应视图与重置视角；点击节点沿用既有联动（条目→选中条目并定位进程，文档→打开文档面板）。
- 布局是纯函数：相同输入产出相同坐标，测试与视图共用同一份几何。

## 2. 非目标

- 不做力导向物理模拟、不做入场动画、不引入第三方图库。
- 不改 Graph / Links / Matrix / Coverage / Evidence 的既有布局与导出格式。
- 不做类型的自定义重命名、手工分组或拖拽归簇。
- 不改变任何规则结论、缺口计数或合规判断：类型只是显示分组。
- 不新增导出格式；Galaxy 复用 `GraphMap` 的 CSV 导出（导出的是同一批可见节点）。

## 3. 数据模型

| 类型 | 字段 | 说明 |
| --- | --- | --- |
| `TraceGalaxyType` | `Key` | 类型键，`item:<TraceNodeKind>` 或 `doc:<kind>` |
| | `Label` | 显示名，如 `System Requirement`、`Document · requirement` |
| | `IsDocument` | 是否文档类型 |
| | `Count` | 该类型的节点数（不受类型过滤影响） |
| `TraceGalaxyCluster` | `Key` / `Label` / `Count` | 同类型键与数量 |
| | `X` / `Y` / `Width` / `Height` | 气泡包围盒 |
| | `CenterX` / `CenterY` | 簇心，用于 hub 连线 |
| | `IsDocument` | 文档簇，视图用不同描边 |
| `TraceGalaxyMap` | `Clusters` | 按类型排序的簇列表 |
| | `Nodes` / `Edges` | 复用 `TraceKnowledgeNode` / `TraceKnowledgeEdge` |
| | `HubX` / `HubY` / `HubRadius` / `HubLabel` | 中央 hub |
| | `Width` / `Height` | 画布尺寸 |
| | `ItemCount` / `DocumentCount` / `GapCount` / `HiddenCount` | 计数，仅用于文案 |

`TraceKnowledgeNode` 增加 `ClusterKey`（默认为空），让节点与簇一一对应；其余字段（缺口标记、状态、度数）语义不变。

## 4. 布局算法

1. 先调用 `TraceKnowledgeGraph.Build` 得到过滤后的节点、边与缺口标记，Galaxy 不重复实现缺口规则。
2. 归类：条目 `item:<Kind>`，文档 `doc:<Kind>`；簇顺序固定为「条目按 `TraceNodeKind` 枚举序，文档在其后按 kind 名序」，因此同一份数据每次渲染顺序一致。
3. 簇内网格：列数 `clamp(ceil(sqrt(n * (h+gy) / (w+gx))), 1, 8)`；节点按 `CompareNodes` 同样的稳定序填入，行优先。
4. 气泡尺寸 = 网格尺寸 + 内边距 + 顶部标签高度；宽度不小于 170，保证类型名可读。节点网格在气泡内水平居中，坐标 = 气泡左上 + 标签高 + 内边距 + 行列偏移；标签居中显示、超长省略，完整类型名与数量在 ToolTip 里。
5. 环状排布：`n` 个簇心均分在半径 `R` 的圆环上，起始半径取「最大簇对角/2 + hub 半径 + 间隙」；若任意两个气泡包围盒相交（留 16 间距），`R *= 1.08` 重排，最多 40 次。超过上限直接按最后一次结果落位，不抛异常。
6. 归一化：整体平移使最小坐标为画布内边距，hub 取圆环中心，画布尺寸 = 内容包围盒 + 内边距；画布宽度不小于传入的视口宽度。
7. 边只保留两端都可见的知识边；hub→簇心由视图形状绘制，不进入 `Edges`。
8. 没有可见节点时返回 `TraceGalaxyMap.Empty(width)`，视图显示空状态文案。

## 5. 视图

- `TraceExplorerView` 的模式条新增 `Galaxy` 按钮（`CommandParameter="Galaxy"`），与 `Graph` 并列。
- Galaxy 工具条：`All (n)` + 每类型 chip（带计数）、`Documents`、`Gaps`、`N node(s) · M link(s)` 计数、`− / 百分比 / +`、`Fit`、`Reset view`。
- 画布：`ScaleTransform` + `TranslateTransform` 绑定缩放与平移；滚轮缩放（0.25–2.0），按住左键拖动平移，`Fit` 按视口算比例，`Reset view` 回到 100% 居中。
- 图例：条目节点、文档节点、缺口描边、hub。
- 空状态：未扫描文件夹沿用既有文案；有进程但无节点时显示“No node matches the current filters.”。

## 6. 交互

- 切换类型 chip 或 `Documents` / `Gaps` 立即重建布局；被隐藏的类型连气泡一起消失，计数文案同时更新。
- 关系与状态开关复用 Links/Graph 已有的 `LinkRelationToggles` / `LinkStatusToggles`，三处一致。
- 点击条目节点：选中条目、定位到所属进程（与 Graph 相同）；点击文档节点：打开文档面板，不改动条目选择。
- 缩放与平移属于视图状态，重建数据时保留，不因过滤而重置。

## 7. 测试

- Core：类型枚举与计数正确；每个节点落在自己簇的气泡内；簇气泡两两不相交；类型过滤只留下选中的簇；空图返回空映射；两次构建坐标完全一致；缺口标记与 Graph 一致。
- App：切到 Galaxy 后 `IsGalaxyMode` 为真且节点数与 Graph 一致；chip 过滤后节点减少、`All` 恢复；缩放在 0.4–2.0 内夹取；`Fit` 后缩放 > 0；点击节点联动条目选中与文档面板。

## 8. 发布门槛

- 先 `dotnet test PolyPane.slnx -c Release`，再 `dotnet build PolyPane.slnx -c Release`，0 警告。
- 界面改动必须给渲染证据：本仓库沿用「单文件 HTML 同构 demo + Chromium 截图」的惯例，并在发布说明中写明这是同构渲染证据、不是桌面实测。
- 未取得渲染证据前不得发布。

# Process Assurance 区域 V 模型可视化设计

日期：2026-12-23　状态：待评审　关联：SUP.7 / SUP.8、Trace Explorer

## 1. 目标

把 Trace Explorer 右侧「PROCESS ASSURANCE」的 4 列网格，升级为一张可交互的 **V 模型**：
左臂为分解过程、底部为详细设计与实现、右臂为验证过程，每个过程站点上挂载该过程的**证据包 / 基线 / 缺口**信息，
让评审者一眼看出「哪一段有证据、哪一段缺证据、哪一段有缺口」。

现有网格保留为「列表模式」，两种视图可切换，不改动任何扫描、评估或证据存储逻辑。

## 2. 现状与数据基础

| 数据 | 现有类型/属性 | 在 V 模型里的用途 |
| --- | --- | --- |
| 过程评估 | `TraceAssuranceReport.Processes`（`TraceExplorerViewModel.Assessments`） | 站点状态（Ready / Attention / Blocked）、NodeCount、Gap/Suspect/Error |
| 证据包 | `TraceEvidencePackage.Manifest`（PackageId、CreatedAt、SourceRevision、BaselineId/Hash、Status、Files[Name,Sha256,Length]） | 站点下方证据 chip 与详情抽屉 |
| 基线 | `TraceBaseline`（BaselineId、Hash） | 站点 `BL-xxxx` 徽标；证明该证据对应哪次冻结 |
| 工作产品 | `graph.Nodes`（按 `Processes` 归组） | 站点条目数，点击后联动左侧树 |
| 文档 | `SupDocument`（`SupConfigurationStatus`） | 图表右上角的文档审批汇总，不占站点 |
| 缺口诊断 | `TraceDiagnostic`（MissingAllocation / Implementation / Verification / IsolatedNode） | 站点缺口角标 |

关键结论：**证据挂载不需要新数据结构**。`TraceAssessmentDocument.Processes` 已经按过程拆分出状态与 findings，
`TraceEvidencePackage.Manifest` 已经带有基线、来源版本与文件哈希；V 模型只是换一种呈现方式。

## 3. 信息架构

```
SYS.1 ─┐                                        ┌─ SYS.5
SYS.2 ──┐                                      ┌── SYS.4
SYS.3 ───┐          （虚线 = 验证对应）        ┌─── SWE.6
SWE.1 ────┐                                  ┌──── SWE.5
SWE.2 ─────┐                                ┌───── SWE.4
           └──── SWE.3（详细设计与实现，V 底）─────┘
```

| 站点 | 过程 | 臂 | 验证对应 |
| --- | --- | --- | --- |
| 1 | SYS.1 利益相关方需求 | 左 | — |
| 2 | SYS.2 系统需求 | 左 | SYS.5 |
| 3 | SYS.3 系统架构 | 左 | SYS.4 |
| 4 | SWE.1 软件需求 | 左 | SWE.6 |
| 5 | SWE.2 软件架构 | 左 | SWE.5 |
| 6 | SWE.3 详细设计与单元 | 底部 | SWE.4 |
| 7 | SWE.4 单元验证 | 右 | SWE.3 |
| 8 | SWE.5 软件集成测试 | 右 | SWE.2 |
| 9 | SWE.6 软件合格性测试 | 右 | SWE.1 |
| 10 | SYS.4 系统集成测试 | 右 | SYS.3 |
| 11 | SYS.5 系统合格性测试 | 右 | SYS.2 |

SUP.1–SUP.10 不进入 V 形态（它们是横切过程），以图表下方的「过程条」形式呈现（可选，M5）。

## 4. 证据包挂载规则

1. **主键是过程名**：证据包 manifest 的评估文档按 `Process` 分组，站点直接读取对应过程的状态、缺口数、findings。
2. **chip 文案**：`EP-2026-12-23T10-15-02Z · rev 15f8ae5f81 · 3 files`；hover 展示 `BaselineId / BaselineHash(8位) / Status`。
3. **共享证据**：一个包覆盖多个过程时，在首个过程显示 chip，其余站点显示同色小圆点，详情抽屉标注 `shared with SYS.3, SWE.1`。
4. **无证据**：站点显示灰色虚线边框 + `no evidence`，状态不显示 Ready，即使该过程自身 0 缺口。
5. **基线徽标**：`BL-0001` 显示在站点右上角；未冻结基线时隐藏。
6. **文档状态**：右上角 `documents 0/6 approved`，点击跳转 Documents 面板，不挂在站点上，避免「证据包」与「受控文档」混淆。

## 5. 交互

| 操作 | 行为 |
| --- | --- |
| 悬停站点 | 站点描边加粗；配对站点与虚线高亮；配对站点显示 `verified by` 标签 |
| 单击站点 | 选中该过程：左侧树滚动到该过程分组并展开；底部 Selected Item 保持现有行为 |
| 单击 chip | 打开证据抽屉：PackageId、CreatedAt、SourceRevision、Baseline、Status、Files 列表与 SHA-256 前 12 位 |
| 顶部 `V model / Grid` | 切换视图；选择持久化到 `AppSettings.AssuranceView`（默认 `VModel`） |
| `仅看问题` 勾选 | 只渲染 Attention / Blocked / NoEvidence 站点，其余降为灰色小圆点 |
| 空状态 | 无扫描结果时渲染骨架 V 与 `Create demo project` 按钮，复用现有命令 |

## 6. 视觉规格

- 画布高度：`440`（左臂 5 个站点 + 底部 SWE.3，站点最小间距 ≥64；窗口宽度 `< 900` 时回退列表模式），左右留白 `24`。
- 站点卡：`156 × 56`，圆角 `6`，1px 边框，`SurfaceAltBrush` 底；过程号 `FontWeight=SemiBold`，过程名 11px 次要色。
- 状态色（走主题资源，不写死）：Ready = SuccessBrush，Attention = WarningBrush，Blocked = ErrorBrush，NoEvidence = 1px 虚线 `BorderBrush` + `MutedTextBrush`。
- 脊线：2px `BorderBrush` 折线；配对虚线 1px、`Opacity 0.35`，悬停时 `AccentBrush`。
- 证据 chip：高 20，圆角 10，`AccentMutedBrush` 底；多证据折叠为 `+2`。
- 动效：站点 hover 120ms 描边过渡；选中站点 1.5px 强调色描边（沿用 `FilePaneView` 活动窗格语言）。

## 7. Avalonia 实现方案

| 层 | 文件 | 内容 |
| --- | --- | --- |
| Core | `src/PolyPane.Core/Traceability/VModelLayout.cs` | 纯函数：输入 `width/height` 与 11 个过程，输出每个站点的 `(X, Y)`、脊线折点、配对线段。可单测。 |
| Core | `src/PolyPane.Core/Traceability/VModelStation.cs` | `record VModelStation(string Process, string Title, VModelArm Arm, int Index, string? CounterpartProcess)`；`BuildMap` 汇总过程→站点。 |
| App VM | `src/PolyPane.App/ViewModels/VModelViewModel.cs` | 由 `TraceAssuranceReport` + `TraceEvidencePackage` + `TraceBaseline` 组装 `ObservableCollection<VModelStationViewModel>`，暴露 `SelectedStation`、`ShowOnlyIssues`、`EvidenceChips`。 |
| App VM | `TraceExplorerViewModel.cs` | 新增 `VModel` 属性、`AssuranceView`（枚举 `VModel / Grid`）与 `ToggleAssuranceViewCommand`；扫描完成后重建 VModel；选中站点时联动 `Groups`。 |
| View | `src/PolyPane.App/Views/VModelView.axaml(.cs)` | `Canvas` + `Polyline` 画脊与配对线；`ItemsControl` 用绝对定位承载站点卡；`Popup`/底部抽屉展示证据详情。 |
| View | `TraceExplorerView.axaml` | 第 96–140 行的 PROCESS ASSURANCE 区块改为：头部切换按钮 + `ContentControl`（VModelView / 现有 Grid）；网格模板保持不变。 |
| 设置 | `SettingsModels.cs` / `MainWindowViewModel` | 新增 `AssuranceView`（默认 `"VModel"`），沿用现有 `ApplyAdditionalSettings` / `CaptureAdditionalSettings` 钩子。 |

布局计算放 Core 的原因：站点坐标、回退阈值、配对关系都是纯数据，可以单测，避免在 XAML 里硬编码百分比。

## 8. 测试与验收

单元测试（Core）：
1. `VModelLayout` 在 1280×320 下左右臂 X 单调递增、Y 单调递减，站点不重叠。
2. 宽度 `< 900` 时返回 `UseGridFallback = true`。
3. 配对关系对称（`SYS.2 ↔ SYS.5` 等 5 组）。
4. 证据映射：给定两个证据包覆盖 SYS.* 与 SWE.*，站点 chip 数与 shared 标记正确；无证据过程标记为 NoEvidence。

UI 验收：
- 用 `Create demo project` 生成 `polypane-demo` 后，V 模型 11 个站点全部 Ready，脊线与配对虚线正确。
- 冻结基线并生成证据包后，站点出现 `BL-*` 与 chip，抽屉中的 SHA-256 与 `TraceEvidenceStore` 写出的文件一致。
- 删除一个测试节点制造缺口，对应站点变为 Attention/Blocked，`仅看问题` 只保留该站点。
- 网格模式与 V 模型模式切换后重启应用，视图选择保持不变。

## 10. 四种视图与取舍

平铺 V 负责「总览与汇报」，但它装不下明细、也看不出链路是否连续，因此定为**四种视图并存**，共用一个数据源（`TraceAssuranceReport` + 证据包 + 基线 + 工作产品），互不复制扫描逻辑。

| 视图 | 回答的问题 | 数据映射 | 主要交互 | 适用场景 |
| --- | --- | --- | --- | --- |
| V 模型（平铺） | 11 个过程谁 Ready、谁有缺口 | 过程 → 站点；证据包 → chip | hover 配对、点击站点、仅看问题 | 汇报、每日扫一眼 |
| 覆盖高亮 V | 这个证据包覆盖了哪几段，链路是否连续 | 证据包 → 覆盖站点集合 | 选择证据包后高亮覆盖站点，未覆盖站点变暗 | 证据评审、冻结基线前自检 |
| 证据矩阵 | 哪一格没有证据、属于哪次基线 | 行=过程，列=证据包/基线/缺口 | 单元格点击 → 证据抽屉；空单元格直接暴露 | 审计核对、交付检查 |
| 可钻取 V | 某个过程的节点、证据、基线明细 | 过程 → 节点 → 证据包 → 基线 | 默认只展开有问题的过程，逐层展开 | 逐条评审、问题定位 |
| 追溯链路图 | 这条需求最终连到哪些代码与测试 | 节点=工作产品，边=关系 | hover 高亮上下游链路，点击节点看证据归属 | 变更影响分析 |

视图切换：`AssuranceView` 枚举 `VModel / Coverage / Matrix / Drill / Link`，默认 `VModel`，选择持久化到 `AppSettings`。

### 10.1 覆盖高亮 V

- 顶部新增证据包选择条（`全部 / EP-… / EP-…`），来源为 `.polypane/trace/evidence/` 下的包清单。
- 选中包后：其覆盖站点显示强调色描边 + `covered` 标签；未覆盖站点降为 40% 透明度；配对虚线只保留覆盖区间。
- 若某个包一个站点都没覆盖（例如只含文档），显示提示「该包未包含过程评估」。

### 10.2 证据矩阵

- 行 = 11 个过程（含 SUP 汇总行可选），列 = `状态 / 条目数 / 每个证据包 / 基线 / 缺口数`。
- 单元格：`✓`（覆盖，强调色）、`—`（无证据，灰色）、`⚠ n`（缺口）。
- 空单元格就是「该过程没有证据」的直接证据，不需要再点开。
- 点击行 → 同步左侧树；点击证据列 → 打开证据抽屉。

### 10.3 可钻取 V

- 左右臂折叠为两列「分解 / 验证」列表，每行显示过程号、状态、条目数、证据数。
- 默认只展开状态非 Ready 的过程；`展开全部` 一键切换。
- 展开后三级：`节点（ID · 类型 · 标题）` → `证据包（PackageId · 基线）` → `发现项（Finding）`。

### 10.4 追溯链路图

- 节点按过程分层（SYS.1 → SYS.2 → SYS.3/SWE.1 → SWE.2 → SWE.3 → 验证过程），边为三次贝塞尔。
- 节点颜色按状态：Ready / Attention / Blocked / NoEvidence；边类型用线型区分（实线 implements/allocated_to、虚线 verified_by、点线 refines）。
- hover 节点高亮其全部上下游边；点击节点在详情区显示其证据归属与修订。

## 11. Demo

原型：`docs/prototypes/v-model/index.html`（自包含单文件，可直接浏览器打开）。

- 数据：`polypane-demo` 的 12 个节点、12 条关系、11 个过程，2 个模拟证据包（基线 `BL-0001`）；SWE.5 故意无证据、SYS.2 故意带 1 条缺口。
- 五种模式：`V model`（平铺）、`矩阵`（证据矩阵）、`钻取`（可钻取 V）、`链路`（追溯链路图）、`Grid`（现有网格），以及证据包选择条、`仅看问题`、浅色/深色切换。
- 该原型只验证信息架构与视觉密度，交互未接 Avalonia 数据。

## 12. 里程碑与风险

| 阶段 | 内容 |
| --- | --- |
| M1 | Core：`VModelLayout`、矩阵单元格、链路分层计算 + 单测 |
| M2 | `VModelViewModel` 与四种视图数据（覆盖集合、矩阵、钻取树、链路图） |
| M3 | V 模型平铺渲染 + 覆盖高亮 + 证据包选择条 |
| M4 | 证据矩阵 + 可钻取 V + 行/站点联动 |
| M5 | 追溯链路图 + 视图持久化 + 空状态 + 截图验收 |

风险：
- 窗口较窄时 V 形态拥挤 → 已定回退阈值 900px，回退到矩阵或 Grid。
- 证据包与过程非一一对应 → 按 `Processes` 挂载 + shared 标记，不复制 chip。
- 站点数量随过程自定义变化 → `VModelLayout` 以「臂 + 序号」驱动，允许未来追加过程而不改视图。
- 链路图节点规模变大后拥挤 → 默认只渲染选中节点上下游 2 跳，其余折叠为 `+n` 聚合点。

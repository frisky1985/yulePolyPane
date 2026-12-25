# 渐进披露：把 17 张卡折成三段

- 版本：v2.20.0–v2.20.2
- 关联：[专家检视](../assessments/2026-12-25-expert-panel-review.md)（S5）

## 1. 问题

追溯工作台在 v2.18.0 时是一列到底：左列 9 张卡、右列 8 张卡，全部同权重平铺（`TraceExplorerView.axaml` 左列 `Grid.Row="2" Grid.Column="0"`、右列 `Grid.Column="1"`）。集成交互（Feishu、GitLab、Team、审批）与交付动作（基线、导出、模板、规则）跟「看条目、看缺口」混在一起，滚动条成了导航。

## 2. 设计

### 2.1 默认只留判定区

| 区 | 内容 | 默认 |
| --- | --- | --- |
| 判定区（常显） | PROCESS ASSURANCE（七种视图）、Items 表、下一步提示 | 显示 |
| `ASSESS` 补充区（常显） | COVERAGE、SELECTED ITEM、ATTRIBUTES、DOCUMENT | 显示 |
| `CONNECT` | FEISHU、DOCS、GITLAB、TEAM、APPROVALS | 收起 |
| `DELIVER` | AUTHORING、BASELINE、REVIEW EXPORTS、XLSX TEMPLATE、RULES、TEMPLATES | 收起 |
| `ACTIVITY` | AUDIT、ACTIVITY 日志 | 收起 |

改动方式：用 Avalonia 内置 `Expander` 就地包住既有卡片，**不移动卡片、不改宽度**——300+ 行的跨列搬迁只会放大回归面。左列 `CONNECT` 折叠后只剩一行标题，视觉上相当于把集成配置从「常驻」降级为「按需」。

> 偏差说明：专家检视的 S5 写的是三段（AUDIT/ACTIVITY 归入 CONNECT）。实现时把活动日志单独成段，因为它在右栏、与交付物同列，合并会逼着用户为了看审批日志展开集成配置。三段折叠的意图（默认只留判定区）不变。

### 2.2 状态不外泄

折叠不等于隐藏信息：每段标题保留下方一行摘要，直接绑定既有状态属性；只有组合文本使用只读计算属性，不引入新的业务计算：

| 段 | 摘要来源 |
| --- | --- |
| `CONNECT` | `ConnectStatusText`：取 `FeishuStatusText`、`GitLabStatusText`、`TeamStatusText` 中首个非空值 |
| `DELIVER` | `DeliverStatusText`：组合 `BaselineTitle` 与 `ExportTitle` |
| `ACTIVITY` | `AuditStatusText` |

### 2.3 ViewModel

新增四个 `ObservableProperty`（默认 `IsConnectExpanded = IsDeliverExpanded = IsActivityExpanded = false`）与 `IsAssessExpanded = true`；不新增配置文件——展开状态只活在本次会话，记为有意保留。

命令面板 `view` 分支增加四个命中项：`view assess` / `view deliver` / `view connect` / `view activity`。后三项展开对应段；`view assess` 将 `IsAssessExpanded` 置为 true 并收起其余三段，保证命令有可见效果（`Expander` 双向绑定，展开后用户自己滚动）。

### 2.4 创作入口回归修复（v2.20.2）

`AUTHORING` 位于默认收起的 `DELIVER` 中，导致工具栏 `+ Item` / `+ Doc` 虽然切换了 `AuthoringMode`，用户却看不到面板。两个命令在打开对应模板时必须同时展开 `DELIVER`；关闭模板时不改变用户的折叠选择。

## 3. 有意保留

- 不做 tab：评估场景需要一屏同时看到判定与条目（E1 的反对意见）。
- 展开状态不持久化：先验证「默认收起」是否真的降低找东西的成本，再决定要不要落盘。
- 卡片内部布局不改：`Expander` 只是外框。

## 4. 验收

- 新图扫描后：`IsAssessExpanded = true`，`IsDeliverExpanded`、`IsConnectExpanded`、`IsActivityExpanded` 均为 false。
- 面板 `view deliver` 命中后 `IsDeliverExpanded = true`；随后执行 `view assess`，其余三段全部收起。
- 段标题摘要随连接器、基线与导出状态更新；`CONNECT` 在前一状态为空时回落到下一项。
- 工具栏 `+ Item` 与 `+ Doc` 在 `DELIVER` 默认收起时也能显示对应创作面板。
- 全量 `dotnet test`：479 全绿（Core 470 + App 9）；`dotnet build`：0 警告。
- XAML 编译绑定不报错（`Expander.Header` 内容仍是普通 `TextBlock`，模板 `x:DataType` 未变）。

# PolyPane 专家头脑风暴与高优先级落地计划

日期：2026-12-23　版本基线：v1.0.2 + `7c546c2`（窗格拖拽缩放）

## 1. 摘要

以「资深桌面文件管理器产品专家 + 效率工具重度用户 + UI 设计评审」三种视角对 PolyPane 做一次头脑风暴，
从 **使用便携性**（含绿色便携与上手便捷两层）、**高效性**、**美观度** 三个角度给出优化建议，并**直接实施全部高优先级项**（H1–H8）。

实施完成后：单文件命令行打开目录、设置目录只读时自动回退、`Ctrl+F`/`F6`/`Alt+Up`/`Ctrl+Shift+C` 快捷键补齐、
视图切换与布局快捷键冲突消除、分隔条可被发现。

## 2. 现状分析（代码事实）

| 领域 | 现状 | 位置 |
| --- | --- | --- |
| 便携性 | 设置固定写入 `AppContext.BaseDirectory/Data/settings.json`，目录不可写时 `JsonSettingsService` 构造函数 `Directory.CreateDirectory` 直接抛异常；无回退 | `App.axaml.cs:30`、`JsonSettingsService.cs:19-25` |
| 便携性 | 启动参数被忽略（`desktop.Args` 未使用），无法用 `PolyPane.exe D:\dir` 直达 | `Program.cs:8`、`App.axaml.cs:15-23` |
| 易用性 | 过滤器只能在 UI 点击，无快捷键；地址栏有 `Ctrl+L` | `FilePaneView.axaml:113-122`、`MainWindow.axaml.cs:44-48` |
| 易用性 | 无「切换活动窗格」快捷键；活动窗格只能靠鼠标点击 | `FilePaneView.axaml.cs:181-184` |
| 易用性 | 无「上一级」快捷键（有按钮与 `GoUpAsync`） | `FilePaneView.axaml:103-105` |
| 高效性 | 无「复制路径」；右键菜单无对应项 | `FilePaneView.axaml:195-216` |
| 高效性 | `Ctrl+1/2` 同时触发视图切换（`Window.KeyBindings`）与布局切换（`OnWindowKeyDown`），语义冲突 | `MainWindow.axaml:15-18`、`MainWindow.axaml.cs:63-74` |
| 美观度 | 三个分隔条 `Background="Transparent"`，无 hover/pressed 反馈，用户不知道可拖 | `MainWindow.axaml:304-310, L344-361` |
| 已具备 | 主题字典（Light/Dark/System）、工具按钮样式、窗格活动高亮条 | `App.axaml:9-80`、`FilePaneView.axaml:229` |

## 3. 头脑风暴结论（按角度与优先级）

### 3.1 使用便携性

| 编号 | 建议 | 优先级 | 本次 |
| --- | --- | --- | --- |
| P1 | 支持命令行目录/文件参数，双击/终端直达目标目录 | 高 | ✅ |
| P2 | 设置目录不可写（U 盘只读、Program Files）时回退到用户数据目录，而不是崩溃 | 高 | ✅ |
| P3 | 提供 `scripts/publish-portable.sh` 一键产出 win-x64 便携包（单文件 + 自包含） | 中 | ❌ |
| P4 | Linux/macOS 便携包与 `--portable` 显式开关 | 中 | ❌ |
| P5 | 首次启动引导卡片（快捷键速查） | 中 | ❌ |
| P6 | 系统「打开所在文件夹」集成、最近使用列表 | 低 | ❌ |

### 3.2 高效性

| 编号 | 建议 | 优先级 | 本次 |
| --- | --- | --- | --- |
| E1 | `Ctrl+F` 聚焦当前窗格过滤框，`Esc` 清空并回到列表 | 高 | ✅ |
| E2 | `F6` / `Shift+F6` 循环切换活动窗格并把焦点交给文件列表 | 高 | ✅ |
| E3 | `Alt+Up` 回到上一级 | 高 | ✅ |
| E4 | `Ctrl+Shift+C` 复制选中项完整路径（右键菜单同步提供） | 高 | ✅ |
| E5 | 消除 `Ctrl+1/2` 视图/布局双触发，视图切换改为 `Ctrl+Shift+1/2` | 高 | ✅ |
| E6 | 命令面板（`Ctrl+Shift+P`） | 中 | ❌ |
| E7 | 批量重命名、递归搜索、跨窗格同步滚动 | 中 | ❌ |
| E8 | 大目录首屏骨架屏与增量加载 | 中 | ❌ |

### 3.3 美观度

| 编号 | 建议 | 优先级 | 本次 |
| --- | --- | --- | --- |
| V1 | 分隔条 hover/pressed 时显示强调色细线，保持 4px 视觉宽度 | 高 | ✅ |
| V2 | 标签页关闭按钮仅在选中/悬停时出现，降低噪声 | 中 | ❌ |
| V3 | 紧凑密度模式（行高 22/28 两档） | 中 | ❌ |
| V4 | 空状态插画与操作引导 | 低 | ❌ |
| V5 | 状态栏信息分组与字号层级调整 | 低 | ❌ |

## 4. 实施变更（H1–H8）

### H1 分隔条可发现性（V1）

文件：`src/PolyPane.App/MainWindow.axaml`

- `Window.Styles` 新增：

```xml
<Style Selector="GridSplitter.split">
  <Setter Property="Background" Value="Transparent" />
  <Setter Property="CornerRadius" Value="2" />
</Style>
<Style Selector="GridSplitter.split:pointerover">
  <Setter Property="Background" Value="{DynamicResource AccentBrush}" />
  <Setter Property="Opacity" Value="0.55" />
</Style>
<Style Selector="GridSplitter.split:pressed">
  <Setter Property="Background" Value="{DynamicResource AccentBrush}" />
  <Setter Property="Opacity" Value="0.85" />
</Style>
```

- 给导航分隔条、`PaneColumnSplitter`、`PaneRowSplitter` 加 `Classes="split"`（保留原 4px 宽度与透明底）。

### H2 `Ctrl+F` 聚焦过滤器（E1）

文件：`src/PolyPane.App/Views/FilePaneView.axaml`、`FilePaneView.axaml.cs`、`MainWindowViewModel.cs`、`MainWindow.axaml.cs`

- 过滤器 `TextBox` 命名 `FilterBox`，增加 `KeyDown="OnFilterKeyDown"`。
- `FilePaneView` 新增 `public void FocusFilter()`（`FilterBox.Focus(); FilterBox.SelectAll();`）与
  `OnFilterKeyDown`：`Escape` → `_viewModel.SelectedTab.FilterText = string.Empty;` 并 `FileGrid.Focus()`，标记已处理。
- `MainWindowViewModel` 新增 `FocusFilterRequested` 事件与 `[RelayCommand] private void FocusFilter()`（与现有 `FocusAddress` 同构）。
- `MainWindow.axaml.cs`：`OnWindowKeyDown` 中 `Ctrl+F` → `Execute(_viewModel.FocusFilterCommand)`；
  新增 `FocusActiveFilter()`，沿用 `GetVisualDescendants().OfType<FilePaneView>()` 定位活动窗格；订阅/退订事件。

### H3 `F6` / `Shift+F6` 切换窗格（E2）

文件：`MainWindowViewModel.cs`、`FilePaneView.axaml.cs`、`MainWindow.axaml.cs`

- `MainWindowViewModel.CyclePane(int direction)`：取 `Panes.Take(Layout)`，按 `ActivePane` 索引循环后设置 `ActivePane`。
- `FilePaneView.FocusFiles()` → `FileGrid.Focus()`。
- `OnWindowKeyDown` 的 `switch (e.Key)` 增加 `case Key.F6: _viewModel.CyclePane(shift ? -1 : 1); FocusActiveFiles(); break;`。

### H4 `Alt+Up` 上一级（E3）

文件：`MainWindow.axaml.cs`、`FilePaneView.axaml`

- `alt` 分支由 `Key.Left or Key.Right` 扩展为 `Key.Left or Key.Right or Key.Up`，`Key.Up` 执行 `_viewModel.UpCommand`。
- 上一级按钮 tooltip 改为 `Parent folder (Alt+Up)`；过滤器 tooltip 补充 `Ctrl+F`。

### H5 复制路径（E4）

文件：`FilePaneView.axaml`、`FilePaneView.axaml.cs`、`MainWindow.axaml.cs`

- `FilePaneView` 新增 `public async Task CopySelectedPathsAsync()`：取 `SelectedTab.SelectedPaths`，
  用 `TopLevel.GetTopLevel(this)?.Clipboard` 写入 `string.Join(Environment.NewLine, paths)`；
  成功后 `Workspace.ReportStatus($"Copied {paths.Count} path(s).")`。
- 右键菜单在 `Open Containing Folder` 之后新增 `<MenuItem Header="Copy Path (Ctrl+Shift+C)" Click="OnCopyPathsClick" />`。
- `OnWindowKeyDown` 的 `control && !alt` 分支最前面处理 `shift && e.Key == Key.C`（避免与已有 `Ctrl+C` 复制文件冲突），
  通过活动 `FilePaneView.CopySelectedPathsAsync()` 执行（MainWindow 复用 H2 的定位方法）。

### H6 快捷键冲突消除（E5）

文件：`MainWindow.axaml`、`MainWindow.axaml.cs`

- `Window.KeyBindings` 改为 `Ctrl+Shift+D1` → `ShowFilesCommand`、`Ctrl+Shift+D2` → `ShowProcessCommand`。
- `OnWindowKeyDown` 的 `control && !alt` 分支：`D1/D2/D4` 仅在 `!shift` 时执行 `SetLayoutCommand`；
  `shift && Key.C` 提前返回（见 H5）。
- 侧栏 `Files`/`Process` 按钮 tooltip 同步为 `Ctrl+Shift+1` / `Ctrl+Shift+2`。

### H7 命令行打开路径（P1）

文件：`App.axaml.cs`、`MainWindow.axaml.cs`、`MainWindowViewModel.cs`

- `App.OnFrameworkInitializationCompleted`：读取 `desktop.Args`，把首个非空参数传给 `new MainWindow()`；`MainWindow` 增加
  `string? startupPath` 字段（默认构造链 `MainWindow() : this(App.CreateDefaultViewModel(out var dialogs))` 不受影响，
  参数通过可选构造参数或属性注入）。
- `MainWindow.OnOpened`：`await _viewModel.InitializeAsync();` 之后若 `startupPath` 非空则
  `await _viewModel.OpenStartupPathAsync(startupPath)`。
- `MainWindowViewModel.OpenStartupPathAsync(string path)`：
  - `Path.GetFullPath` 归一化；目录存在 → `ActivePane.SelectedTab.NavigateAsync(dir)`；
  - 文件存在 → 导航到父目录并选中该文件（复用 `OpenTraceSourceAsync` 中的选中逻辑）；
  - 无效路径 → `ReportError($"Path not found: {path}")`，不改变当前状态。

### H8 设置目录回退（P2）

文件：`App.axaml.cs`

- 新增 `private static string ResolveSettingsDirectory()`：
  1. `portable = Path.Combine(AppContext.BaseDirectory, "Data")`；
  2. 尝试 `Directory.CreateDirectory` + 写/删探针文件，成功即返回；
  3. 捕获 `IOException`/`UnauthorizedAccessException` 后返回
     `Path.Combine(Environment.GetFolderPath(SpecialFolder.ApplicationData), "PolyPane")`；
     若该值为空则退到 `LocalApplicationData`，仍为空则 `AppContext.BaseDirectory`。
- `CreateDefaultViewModel` 改用该方法。`JsonSettingsService` 本身不改。

## 5. 假设与决策

- 不引入新依赖、不改设置模型字段，因此无需新增 Core 单测；`App` 项目无 UI 测试宿主，相关行为用 Xvfb 实测覆盖。
- 视图切换改到 `Ctrl+Shift+1/2`：`Ctrl+1/2/4` 保持「布局」单一语义，与 `Ctrl+4` 现状一致。
- 复制路径只写文本到剪贴板，不涉及文件操作，不影响撤销栈。
- 分隔条仍为 4px 逻辑宽度（透明），仅增加视觉反馈，不改变布局层级与已保存比例。
- 启动参数只作用于第 1 个窗格的当前标签页，不改变其他窗格恢复的标签。

## 6. 验证

1. `PATH=/tmp/polypane-dotnet:$PATH dotnet test PolyPane.slnx -c Release`（应为 83 项全通过）。
2. `dotnet build PolyPane.slnx -c Release`，要求 0 警告 0 错误；`git diff --check` 无输出。
3. Xvfb 实测（`Xvfb :77` + openbox）：
   - `Ctrl+F` 聚焦过滤框，输入后过滤生效，`Esc` 清空并回到列表；
   - `F6` 在 2/4 窗格间循环切换活动窗格，焦点落到文件列表；
   - `Alt+Up` 返回上级目录；
   - `Ctrl+Shift+C` 后 `xclip -o` 内容为选中项路径；右键「Copy Path」同样生效；
   - `Ctrl+2` 不再切到 Process 视图，`Ctrl+Shift+2` 才切换视图；
   - 鼠标移入分隔条出现强调色细线（截图存档）；
   - `./PolyPane /tmp/compare-demo` 启动后窗格 1 直接位于该目录；传入不存在路径仅报错不崩溃；
   - `chmod -w` 使 `Data` 只读后重启，程序正常运行且设置写入用户目录（`~/.config/PolyPane/Data` 或 `$XDG_CONFIG_HOME`），恢复写权限清理。
4. 回归：1/2/4 布局切换、窗格拖拽比例、重启比例恢复仍正常。

## 7. 交付范围外（记录备查）

P3–P6、E6–E8、V2–V5 均列为中/低优先级，本次不改动，后续可单独排期。

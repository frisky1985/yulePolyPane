# 无头 UI 冒烟：用 ViewModel 走查替代人工点界面

- 版本：v2.18.0
- 关联：[使用友好度评估](../assessments/2026-12-25-usage-friendliness.md)

## 1. 问题

前几版把数据管线（导入 → 差异 → 补丁 → 重扫）都做完了，但“界面上按下去会发生什么”一直只能靠人工走查。本机没有 GUI，编译绑定（`AvaloniaUseCompiledBindingsByDefault=true`）只能证明 XAML 里的属性名与命令名存在，不能证明扫描、导入、应用补丁这条链在真实 ViewModel 上跑得通。

## 2. 设计

新建 `tests/PolyPane.App.Tests`（xunit 2.9.3 + `Avalonia.Headless.XUnit` + `Avalonia.Skia`），直接引用 `PolyPane.App`，用 `[AvaloniaFact]` 在 Avalonia Dispatcher 线程上驱动 **窗口背后同一个** `TraceExplorerViewModel`。

两个必要的技术选择：

- **必须启动 headless 平台**：扫描结束时会构建 V 形图几何（`StreamGeometry`），它要求 `IPlatformRenderInterface` 存在；只引用 ViewModel 会在扫描中途抛 `Unable to locate 'Avalonia.Platform.IPlatformRenderInterface'`，并被 `ScanAsync` 的 `InvalidOperationException` 分支吞成 “Scan failed”。
- **必须在 Dispatcher 线程上跑**：`StreamGeometry` 继承 `AvaloniaObject`，构造与赋值都会 `VerifyAccess`，普通线程池线程会抛 `Call from invalid thread`。`[AvaloniaFact]` 同时提供线程亲和与同步上下文。

`TestAppBuilder` 通过 `[assembly: AvaloniaTestApplication]` 注册：`AppBuilder.Configure<Application>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })`。测试工程自带一个最小 xlsx 写入器（共享字符串、单表），用于构造“审核员改了表格”的输入。

## 3. 三条走查

| 走查 | 断言 |
| --- | --- |
| 扫描一个含 5 条声明的目录 | `ProjectPath` 指向目录、`TableRows` 5 行、`IsEmpty` 为 false、`SYS.1` 判 `Ready`、诊断里没有 duplicate、状态栏有反馈 |
| 扫描空目录 | `IsEmpty` 为 true、表格为空；过程行仍列出但没有任何 `IsReady`（`NodeCount = 0`） |
| Excel 改两笔（标题、负责人/状态）后导入并应用 | `CanApplyImportChanges` 为 true、REVIEW NOTES 出现 `DIFF CHANGE`；应用后 Markdown 里出现新标题、`owner`、`status=in_review`，按钮复位为不可用，重扫仍是 5 行 |

第三条把 v2.13.0–v2.16.0 的“改 Excel 也能回灌”从 Core 单测提到了界面命令层：命令名、`CanExecute` 状态、导入面板文案都真实走了一遍。

## 4. 有意保留

- 不测视觉：布局、主题、控件交互仍需要真 GUI；编译绑定 + 本组测试只覆盖“数据与命令”。
- 不引入 UI 自动化框架（Playwright/WinAppDriver）：目标是数据管线回归，不是像素。

## 5. 验收

- `dotnet test tests/PolyPane.App.Tests`：3 条全绿。
- 全量 `dotnet test PolyPane.slnx`：473 全绿（Core 470 + App 3）。
- `dotnet build PolyPane.slnx`：0 警告。

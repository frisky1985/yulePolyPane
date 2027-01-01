# PolyPane Agent Notes

## 提交与推送

当用户说 “ship”、“提交推送”、“提交并推送”、“合并到 main”，或调用 `/ship` 时，优先运行仓库快捷指令，不要手动拆分 git 命令：

```bash
./scripts/ship.sh "<commit message>"
```

- 提交信息使用 Conventional Commits；用户未提供时，根据 `git status` 与 diff 生成。
- 脚本会暂存全部改动、按需提交、推送 `main`，并在功能分支上以 `--no-ff` 合并到 `main`。
- 只在用户明确要求时执行；失败（冲突、认证错误）立即停止并报告，禁止 force-push 或跳过 hooks。
- 只提交与当前任务相关的文件，避免把演示数据、截图或本地设置带入提交。

## 发布包（强制）

每次对外发布版本，必须同时产出并上传 Windows 与 macOS 的免安装包，缺一不可：

- Windows x64：`PolyPane-<ver>-win-x64.zip`（单文件）与 `PolyPane-<ver>-win-x64-portable.zip`（文件夹版）。
- macOS：`PolyPane-<ver>-macos-arm64.zip`（Apple Silicon）与 `PolyPane-<ver>-macos-x64.zip`（Intel，或 Apple Silicon 上经 Rosetta 2），内容为 `PolyPane.app` 包。
- 每个 zip 必须同时上传对应的 `.sha256`。

统一用 `bash .release-tools/release.sh <ver> <notes-path>` 打包并创建 Release；加 `--no-publish` 只做打包演练、不创建 Release。macOS 包由 Linux 交叉编译，未签名、未公证，发布说明必须写明 Gatekeeper 放行方式、Apple Silicon 的临时签名命令，并且在 macOS 实机启动验证前不得声称已验证。

## 侧边栏层级与文件归位（强制）

维护者已确认这两条规则，凡改动 Processes 树或文件创建路径都必须遵守，不要再单独发明一套：

1. **同一缩进、同一条导轨**：侧边栏里每一行（追溯项、托管文档、以及将来任何新行类型）都是所属模块的**子行**，必须使用同一套 `18px` 导轨列 + 竖线 + 横向刻线的模板；只有分组内**最后一行**截断竖线（`IsLastInGroup`）。不允许出现与模块文件夹左对齐、看起来像同级的行。
2. **文档属于模块，不属于自己的桶**：归属按声明明确程度依次解析——文档的 `processes` → 所在目录 `documents/<module>/` → 标识符中的流程记号（`DOC-SYS1-001` → SYS.1、`DOCX-SYS2-001` → SYS.2）。只有三条线索全无时才落到末尾的 `Documents` 分组；不要为正常文档另建汇总分组。
3. **创建时目录由模块决定**：`+ Doc` / `+ Item` 生成的文件落在模块目录（`documents/<module>/`、`requirements/<module>/`），用户在文件名框里输入的**只取文件名**，其中的目录层级忽略；扩展名统一归一为 `.md`（非 Markdown 不会被扫描，写出去等于看不见）。
4. 分组标题计数把条目与文档合并（`SYS.1  (3)`），不要为文档单独加计数。

## Git 操作（强制）

1. **一律走 `git` 可执行文件**：仓储操作统一用 `PolyPane.Core.Traceability.GitClient`，不要再引 LibGit2Sharp 或在别处另写一套 git 语义；hooks、identity、credential helper、SSH agent 都归 git 自己。
2. **不存凭据**：`.polypane/trace/git.json` 只记仓库根与提交前检查开关，不写 remote URL、不写 token；项目目录里不得出现密钥。
3. **提交只提交选中的路径**：`git add -- <paths>` 后 `git commit -m … -- <paths>`，不许用「顺手 add -A」把工作区其他改动一起带走；整仓提交是单独的入口。
4. **破坏性操作必须二次确认**：撤销未提交更改（`git restore`）与从 Git 移除（`git rm --cached`）都要有确认框，文案写清后果。
5. **提交前跑追溯闸门**：默认开启 `CheckTraceBeforeCommit`，闸门报错时拒绝提交并给出第一条错误与关闭开关的位置。

## 项目约定

- 路线图见 `docs/ROADMAP.md`，技术规格见 `docs/staging/specs/`。
- 验证顺序：`dotnet test PolyPane.slnx -c Release`，再 `dotnet build PolyPane.slnx -c Release`，要求 0 警告。

## UI 发布门槛（强制）

任何改动 `*.axaml`、控件样式或布局尺寸的提交，发布前必须同时具备：

1. 在**有真实显示的环境**完成渲染验证（截图或布局测量），并把证据写进发布说明；
2. 滚动、折叠、尺寸类改动必须给出「改前 / 改后」两组测量值，不允许只写「结构保证」「布局推算」；
3. 本仓库的 headless 环境只能做到视图实例化冒烟（`Explorer_view_constructs_and_shows_headlessly`）：它**不执行真实布局**，所有 `ScrollViewer` 的 extent/viewport 均为 0，因此不构成视觉验证，禁止据此发布布局改动；
4. 未经渲染验证的布局改动一律回滚，不得以「先发了再看」收尾。

### 验收包（维护者选择，长期有效）

UI 类改动由维护者在真机上验收，**先出 Windows portable 包，再由维护者验收**，通过后才创建 GitHub Release：

- 只出一个包供验收，不要先打包全部四包；命令：

  ```bash
  dotnet publish src/PolyPane.App/PolyPane.App.csproj -c Release -r win-x64 \
    --self-contained true -p:PublishSingleFile=false \
    -o artifacts/pkg-build/pkg-verify/PolyPane-<ver>-win-x64-portable
  ```

  然后在 `artifacts/pkg-build` 下压成 `PolyPane-<ver>-win-x64-portable.zip` 并生成 `.sha256`，把路径与校验值告诉维护者。
- 维护者验收期间不得声称「已验证」；发布说明里的未验证项照实写。
- 验收通过后仍按上面的强制约定出齐四包（单文件 + portable + macOS arm64/x64），用 `bash .release-tools/release.sh <ver> <notes-path>` 创建 Release。

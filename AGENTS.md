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

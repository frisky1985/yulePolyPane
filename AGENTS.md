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

## 项目约定

- 路线图见 `docs/ROADMAP.md`，技术规格见 `docs/staging/specs/`。
- 验证顺序：`dotnet test PolyPane.slnx -c Release`，再 `dotnet build PolyPane.slnx -c Release`，要求 0 警告。

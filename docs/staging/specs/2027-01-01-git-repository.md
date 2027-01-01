# Git repository binding and row menus

## Problem

PolyPane could read a project through Git (baseline verification, `git archive`) but the window had no
idea where the repository was. There was no branch, no "3 files changed", and no way to commit the file
you were looking at. The only Git-shaped thing in the UI was the GitLab connector, which talks to a remote
API and has nothing to do with the local working tree.

The maintainer asked for two things at once: a repository configuration, and right-click commands on the
repository that cover the everyday operations — commit, compare, remove. The chosen scope is *small and
safe*: local operations only, no credentials stored, destructive entries confirmed.

## Change

### Core (`PolyPane.Core.Traceability.Git`)

`GitClient` drives the `git` executable, for the same reason `GitCliRevisionSource` already does: the
maintainer's machine has git configured (identity, hooks, credential helper, SSH agent), and a second
implementation of git's semantics would drift from the one those hooks run. Every method returns a
`GitExecResult` instead of throwing, because "commit rejected" is a normal answer that belongs in the
status bar.

- `DiscoverRootAsync(path)` → repository root via `rev-parse --show-toplevel`, null outside a repository.
- `GetStatusAsync(root)` → `GitStatusSnapshot`: branch, ahead/behind, and one `GitFileState` per path with
  the same letters `git status` prints (`??`, `M`, `A`, `D`, `R`, conflict codes). Non-ASCII names are read
  with `-c core.quotePath=false`, and a path that git reports twice (`git rm --cached` prints the staged
  deletion *and* the file as untracked) collapses to one row.
- `GetHeadContentAsync` / `GetHistoryAsync` read the committed version and the commits touching a path.
- `CommitAsync(root, paths, message)` → `git add -- <paths>` then `git commit -m … -- <paths>`. The explicit
  paths are the point: committing one row must not sweep up the rest of the working tree, and an untracked
  file has to be added first or it would be silently skipped. An empty list means the whole tree.
- `DiscardAsync` → `git restore --worktree`; `RemoveFromIndexAsync` → `git rm --cached`, with a
  "not tracked" explanation instead of raw git output when there is nothing to remove.

`GitRepositoryConfig` (`GitRepositoryConfigStore`, `.polypane/trace/git.json`) records an optional explicit
repository root — the case where "nearest `.git` above this folder" is wrong, i.e. worktrees and monorepos
— and `CheckTraceBeforeCommit`. There is deliberately **no remote URL and no token**: authentication stays
in git, so the project folder never holds a secret the tool would then be responsible for.

### App

`GitSession` owns the snapshot and the five operations. One instance lives on `WorkspaceViewModel`, so the
Files pane and the Processes tree cannot disagree about the branch after a commit.

- Files pane: a `Git` submenu in the existing context menu, acting on the selection the same way Rename and
  Delete already do (`Commit Selected…`, `Compare With Committed Version`, `Discard Uncommitted Changes`,
  `Remove From Git (keep the file)`, `File History`, `Refresh Git Status`), plus the branch and change count
  in the footer.
- Processes tree: the same five entries on every row menu, below the existing row actions. Untracked or
  clean rows simply hide the block (`Menu.HasGit`), and `Discard` is disabled when there is nothing to
  discard. Row menus are rebuilt whenever the status changes, because they are built from a snapshot.
- Repository panel in the Connect expander: status line, detected/configured root, the pre-commit switch,
  and `Choose repository` / `Use detected` / `Save check` / `Commit all` / `Open settings`.
- `Compare With Committed Version` writes `HEAD:<path>` to a temp file and reuses the existing comparison
  window, so there is no second diff renderer to keep in step.
- Histories open in a small read-only window (`GitHistoryDialog`) rather than being dumped into the status
  bar.
- Pre-commit gate: `GitSession.BeforeCommit` is wired to `TraceExplorerViewModel.CheckTraceGateAsync`, which
  runs `TraceGate`. A commit is refused with the first error and a pointer to the switch that turns it off.
  This is the one Git feature a generic client cannot offer: the graph lives in the same commits.

## Tests

| Check | Covers |
| --- | --- |
| `The_repository_root_is_found_from_a_nested_folder`, `A_folder_outside_a_repository_has_no_root` | discovery, and its negative |
| `Status_reports_the_branch_and_every_changed_path` | branch name, `M`/`?` badges, `2 changed` summary |
| `Committing_one_path_leaves_the_other_work_uncommitted` | the selected path is committed, the other stays dirty |
| `An_untracked_file_can_be_committed_by_path` | the file is added before the commit, not skipped |
| `Discarding_changes_restores_the_committed_text` | `git restore` semantics |
| `Removing_from_the_index_keeps_the_file_on_disk` | `rm --cached`, duplicate status rows, second call explains itself |
| `The_head_version_is_available_only_for_a_tracked_file` | diff source, and the untracked case |
| `History_lists_the_commits_that_touched_one_path` | newest first, one file only |
| `An_empty_commit_message_is_refused_before_git_runs` | no empty commits |
| `A_missing_config_file_loads_the_defaults`, `The_configured_root_round_trips_through_the_project_file` | `.polypane/trace/git.json`, relative root, defaults |
| `A_row_inside_a_repository_gets_the_git_block_and_the_other_rows_do_not` | the block appears only inside a repository |
| `Committing_one_row_leaves_the_rest_of_the_working_tree_alone` | the row command commits one file, status refreshes |
| `The_trace_gate_stops_a_commit_while_the_graph_has_gaps` | gate blocks, commit count stays 1 |
| `A_clean_graph_passes_the_trace_gate` | the demo chain passes, repository text shown |

All of these run against a real `git` in a temp repository with `GIT_CONFIG_GLOBAL` / `GIT_CONFIG_NOSYSTEM`
pointed away from the developer's config, so a signing key or `autocrlf` setting cannot change the result.

## Verification

- `dotnet test PolyPane.slnx -c Release`: 814 passed, 1 platform-skipped, 0 failed (Core 695, App 119).
- `dotnet build PolyPane.slnx -c Release`: 0 warnings, 0 errors.
- Simulated render: `tools/UiShot` runs the real application on a virtual X display (Xvfb) and photographs
  the Git surfaces into `artifacts/screenshots/20`–`25`. This found four defects that the headless host
  cannot see: the history window clipped `Commit`/`Date` headers, the subject column had no ellipsis,
  every pane's footer claimed the project repository's branch even when browsing outside it, and the pane
  constructor subscribed to a session that was created after the panes (null reference on startup).

## Open item

Six of the changed files are XAML: the row menu entries, the repository panel, the footer status text and
the history window. The screenshots above come from a Linux X server, so font metrics and window chrome
still differ from Windows: the visual result is **not** verified on the target platform. Per AGENTS.md the
Windows portable acceptance package has to be checked on a real display before this ships. In particular:
the `Git` submenu position, whether the footer status squeezes the selection summary at narrow pane
widths, and the wrapped button row in the repository card.

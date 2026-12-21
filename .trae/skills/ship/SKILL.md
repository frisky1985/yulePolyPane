---
name: "ship"
description: "Commits, pushes and merges the current work into main via scripts/ship.sh. Invoke when the user says ship, 提交推送, 提交并推送, or asks to merge into main."
---

# Ship

Run the repository shortcut instead of composing git commands by hand.

## Usage

- `/ship <commit message>` — the message is required, e.g. `/ship feat(ui): align toolbar icons`.
- If the user omits the message, derive a Conventional Commits message from `git status` and the diff.

## Steps

1. Confirm the pending changes belong to the current task; never ship unrelated files.
2. From the repository root run:

   ```bash
   ./scripts/ship.sh "<commit message>"
   ```

3. Report the commit hash, push result and merge outcome.
4. On failure (merge conflict, auth error), stop and report the exact error; never force-push or bypass hooks.

## Notes

- The script stages all changes, commits when something is staged, pushes `main`, and merges a feature branch into `main` with `--no-ff`.
- Requires working credentials for `origin` (for example `gh auth setup-git`).

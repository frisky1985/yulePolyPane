#!/usr/bin/env bash
# Ship the current work: commit, push, and merge into main when run from a branch.
# Usage: scripts/ship.sh "<commit message>"
set -euo pipefail

if [ $# -lt 1 ] || [ -z "${1:-}" ]; then
  echo "usage: scripts/ship.sh \"<commit message>\"" >&2
  exit 2
fi

message="$1"
cd "$(git rev-parse --show-toplevel)"

git add -A
if git diff --cached --quiet; then
  echo "No staged changes; skipping commit."
else
  git commit -m "$message"
fi

branch="$(git rev-parse --abbrev-ref HEAD)"
if [ "$branch" = "main" ]; then
  git push origin main
  echo "Pushed main to origin."
  exit 0
fi

git push -u origin "$branch"
git checkout main
git pull --ff-only origin main
git merge --no-ff "$branch" -m "merge: $branch into main"
git push origin main
echo "Merged $branch into main and pushed."

#!/usr/bin/env bash
# Fails when a tracked file or a commit message in the checked range contains a forbidden pattern.
# Patterns come from the FORBIDDEN_PATTERNS environment variable (one per line, case-insensitive,
# plain text). The output names files and line numbers only, never the matched text, so the
# patterns do not leak into public logs.
#
# Usage: scripts/check-content.sh [<base-ref>]   (with a base ref, commit messages base..HEAD are checked too)
set -euo pipefail

if [[ -z "${FORBIDDEN_PATTERNS:-}" ]]; then
  if [[ "${ALLOW_MISSING_PATTERNS:-false}" == "true" ]]; then
    echo "::notice::FORBIDDEN_PATTERNS is not available (fork pull request); content check skipped."
    exit 0
  fi
  echo "::error::FORBIDDEN_PATTERNS is not set."
  exit 1
fi

patterns_file=$(mktemp)
trap 'rm -f "$patterns_file"' EXIT
printf '%s\n' "$FORBIDDEN_PATTERNS" | sed '/^[[:space:]]*$/d' > "$patterns_file"

status=0
while IFS= read -r -d '' file; do
  [[ -f "$file" ]] || continue
  if lines=$(grep -n -i -F -f "$patterns_file" -- "$file" 2>/dev/null | cut -d: -f1 | paste -sd, -); then
    if [[ -n "$lines" ]]; then
      echo "::error file=$file::forbidden content on line(s) $lines"
      status=1
    fi
  fi
done < <(git ls-files -z)

if [[ $# -ge 1 && -n "$1" ]]; then
  while IFS= read -r sha; do
    if git log -1 --format=%B "$sha" | grep -q -i -F -f "$patterns_file"; then
      echo "::error::forbidden content in the message of commit $sha"
      status=1
    fi
  done < <(git rev-list "$1..HEAD")
fi

[[ $status -eq 0 ]] && echo "Content check passed."
exit $status

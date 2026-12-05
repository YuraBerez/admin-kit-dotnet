#!/usr/bin/env bash
# Fails when a commit in base..HEAD has a machine-generated identity (an e-mail on a local host
# name, for example user@laptop.local) or names an AI assistant as a co-author.
#
# Usage: scripts/check-commits.sh <base-ref>   (no base ref: nothing to check)
set -euo pipefail

if [[ $# -lt 1 || -z "$1" ]]; then
  echo "No base ref; commit check skipped."
  exit 0
fi

status=0
while IFS= read -r sha; do
  for email in "$(git log -1 --format=%ae "$sha")" "$(git log -1 --format=%ce "$sha")"; do
    if [[ "$email" =~ \.(local|lan|localdomain|home|internal)$ || "$email" != *@*.* ]]; then
      echo "::error::commit $sha has a local machine e-mail; set git config user.email"
      status=1
      break
    fi
  done
  if git log -1 --format=%B "$sha" | grep -q -i -E '^co-authored-by:.*(claude|anthropic|copilot|gpt|openai|gemini|cursor)|generated with .*(claude|copilot|chatgpt)'; then
    echo "::error::commit $sha names an AI assistant as co-author; remove the trailer"
    status=1
  fi
done < <(git rev-list --no-merges "$1..HEAD")

exit $status

#!/usr/bin/env bash
# Coverage gate: merge the Cobertura reports of all test projects and check the line coverage.
#
#   scripts/check-coverage.sh <results-dir> [--update-baseline]
#
# <results-dir> holds the coverage.cobertura.xml files (any depth, re-runs of
# scripts/test-retry.sh included: the merge takes the union of the covered lines).
# Counted: the packages under src/. Not counted: test projects, test hosts, samples, tools and
# the generated EF Core migrations.
# Fails when the line coverage is below MIN_COVERAGE, or more than MAX_DROP percentage points
# below the number in .quality/coverage-baseline. --update-baseline raises the baseline when the
# coverage is higher; it never lowers it. Needs reportgenerator (or the .NET 10 `dnx`) and awk.
set -euo pipefail

MIN_COVERAGE=90
MAX_DROP=0.5

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
baseline_file="$root/.quality/coverage-baseline"

dir="${1:-}"
[[ -d "$dir" ]] || { echo "usage: $0 <results-dir> [--update-baseline]" >&2; exit 2; }
update=false
[[ "${2:-}" == "--update-baseline" ]] && update=true

rg=(reportgenerator)
command -v reportgenerator >/dev/null || rg=(dnx -y dotnet-reportgenerator-globaltool@5.6.3)

out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT
"${rg[@]}" -reports:"$dir/**/coverage.cobertura.xml" -targetdir:"$out" \
  -reporttypes:"Cobertura;MarkdownSummaryGithub" -verbosity:Warning \
  -assemblyfilters:"+AdminKit;+AdminKit.Abstractions;+AdminKit.Challenges;+AdminKit.FeatureFlags;+AdminKit.Files;+AdminKit.Files.AzureBlob;+AdminKit.Files.S3;+AdminKit.Identity;+AdminKit.Mcp;+AdminKit.PostgreSql;+AdminKit.Quiz;+AdminKit.SqlServer;+AdminKit.Sqlite;+AdminKit.StoreBilling" \
  -classfilters:"-AdminKit.Data.Migrations.*;-*.Migrations.*" \
  -filefilters:"-*.g.cs;-*/obj/*"

# The first line-rate attribute is the merged total.
rate="$(awk 'match($0, /line-rate="[0-9.]+"/) { print substr($0, RSTART + 11, RLENGTH - 12); exit }' "$out/Cobertura.xml")"
[[ -n "$rate" ]] || { echo "::error::no line-rate in the merged report" >&2; exit 1; }
current="$(awk -v r="$rate" 'BEGIN { printf "%.2f", r * 100 }')"

if [[ -n "${GITHUB_STEP_SUMMARY:-}" && -f "$out/SummaryGithub.md" ]]; then
  { echo "### Line coverage: $current% (minimum $MIN_COVERAGE%)"; echo; cat "$out/SummaryGithub.md"; } >> "$GITHUB_STEP_SUMMARY"
fi

fail() { echo "::error::$*" >&2; echo "✘ $*" >&2; exit 1; }

awk -v c="$current" -v m="$MIN_COVERAGE" 'BEGIN { exit !(c >= m) }' \
  || fail "line coverage $current% is below the minimum $MIN_COVERAGE%"
echo "✔ line coverage $current% (minimum $MIN_COVERAGE%)"

[[ -f "$baseline_file" ]] || fail ".quality/coverage-baseline is missing"
baseline="$(tr -d '[:space:]' < "$baseline_file")"
[[ "$baseline" =~ ^[0-9]+(\.[0-9]+)?$ ]] || fail ".quality/coverage-baseline must hold a number (got '$baseline')"
awk -v c="$current" -v b="$baseline" -v d="$MAX_DROP" 'BEGIN { exit !(c >= b - d) }' \
  || fail "coverage fell from $baseline% to $current% (allowed drop ${MAX_DROP} pp)"
echo "✔ no regression (baseline $baseline%, allowed drop ${MAX_DROP} pp)"

if $update && awk -v c="$current" -v b="$baseline" 'BEGIN { exit !(c > b) }'; then
  echo "$current" > "$baseline_file"
  echo "✔ baseline raised to $current%"
fi

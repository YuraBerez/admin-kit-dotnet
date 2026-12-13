#!/usr/bin/env bash
# Flaky-test policy for `dotnet test` (xUnit on VSTest).
#
#   scripts/test-retry.sh <results-dir> <dotnet test arguments...>
#
# 1. Run `dotnet test` once, with a TRX logger and `--results-directory <results-dir>`.
# 2. If tests failed, re-run ONLY those tests ONCE (`--filter` with their names; the same
#    arguments otherwise, so coverage collection and the framework stay the same). The re-run
#    writes to <results-dir>/retry.
# 3. A test that passes on the re-run is FLAKY: the job stays green, and the test is listed
#    in the job summary ($GITHUB_STEP_SUMMARY), in an annotation and in <results-dir>/flaky.txt.
#    A test that fails again (or does not run again) fails the job.
#
# A failure that is not a failed test (build error, crashed test host, no TRX failure) is not
# re-run: the exit code of the first run is the result.
# Coverage: the re-run collects coverage into <results-dir>/retry. Tools that merge the reports
# (ReportGenerator) take the union of the covered lines, so a re-run cannot count a line twice.
# A theory (data rows) is re-run as a whole method.
# Needs bash 3.2 or newer, awk, sed, sort. No other tool.
set -o pipefail

if [[ $# -lt 2 ]]; then
  echo "usage: $0 <results-dir> <dotnet test arguments...>" >&2
  exit 2
fi

results="$1"; shift
rm -rf "$results"; mkdir -p "$results"
results="$(cd "$results" && pwd)"

# Split the arguments at the first "--": the part after it is for the test run settings and
# must stay last.
before=(); after=(); seen=false; filter=""; prev=""
for a in "$@"; do
  if $seen; then after+=("$a")
  elif [[ "$a" == "--" ]]; then seen=true
  else
    [[ "$prev" == "--filter" ]] && filter="$a"
    before+=("$a")
  fi
  prev="$a"
done

run_tests() { # <dir> [extra argument...]: run dotnet test, keep its exit code
  local dir="$1"; shift
  dotnet test ${before[@]+"${before[@]}"} "$@" --logger trx --results-directory "$dir" \
    ${after[@]+-- "${after[@]}"}
}

# Print the sorted, unique "Namespace.Class.Method" of every result with the given outcome(s)
# (a regular expression on the outcome attribute) in the TRX files below a directory.
trx_names() { # <outcome-regex> <dir> [--no-recurse]
  local outcome="$1" dir="$2" depth=()
  [[ "${3:-}" == "--no-recurse" ]] && depth=(-maxdepth 1)
  find "$dir" ${depth[@]+"${depth[@]}"} -name '*.trx' -print0 2>/dev/null \
    | xargs -0 awk -v want="$outcome" '
        function attr(line, name,   m) {
          if (match(line, " " name "=\"[^\"]*\"")) {
            m = substr(line, RSTART + length(name) + 3, RLENGTH - length(name) - 4)
            return m
          }
          return ""
        }
        /<UnitTestResult / { if (attr($0, "outcome") ~ ("^(" want ")$")) hit[attr($0, "testId")] = 1 }
        /<UnitTest / { cur = attr($0, "id") }
        /<TestMethod / { if (cur != "") { cls[cur] = attr($0, "className"); met[cur] = attr($0, "name") } }
        END { for (id in hit) if (id in met) print cls[id] "." met[id] }
      ' 2>/dev/null | sort -u
}

emit_summary() { # markdown on stdin
  if [[ -n "${GITHUB_STEP_SUMMARY:-}" ]]; then cat >> "$GITHUB_STEP_SUMMARY"; else cat; fi
}

echo "==> test-retry: first run ($results)"
run_tests "$results"
code=$?
if [[ $code -eq 0 ]]; then
  : > "$results/flaky.txt"
  exit 0
fi

failed="$(trx_names 'Failed|Error|Timeout|Aborted' "$results")"
if [[ -z "$failed" ]]; then
  echo "==> test-retry: the run failed (exit $code) but no failed test is in the TRX files: no re-run"
  exit $code
fi

count="$(printf '%s\n' "$failed" | wc -l | tr -d ' ')"
echo "==> test-retry: $count failed test(s), re-running them once"
printf '  %s\n' $failed

# VSTest filter: "FullyQualifiedName=<name>" terms joined with "|"; escape its operator characters.
names=""
while IFS= read -r n; do
  esc="$(printf '%s' "$n" | sed -e 's/[()&|=!~]/\\&/g')"
  names="${names:+$names|}FullyQualifiedName=$esc"
done <<< "$failed"
if [[ -n "$filter" ]]; then
  # Keep the filter of the caller: new filter = (caller filter) & (failed tests).
  rebuilt=(); skip=false
  for a in ${before[@]+"${before[@]}"}; do
    if $skip; then skip=false; continue; fi
    if [[ "$a" == "--filter" ]]; then skip=true; continue; fi
    rebuilt+=("$a")
  done
  before=(${rebuilt[@]+"${rebuilt[@]}"})
  names="($filter)&($names)"
fi

retry="$results/retry"
mkdir -p "$retry"
run_tests "$retry" --filter "$names"
retry_code=$?

passed_again="$(trx_names 'Passed' "$retry")"
failed_again="$(trx_names 'Failed|Error|Timeout|Aborted' "$retry")"

flaky=""; still=""
while IFS= read -r n; do
  if grep -qxF -- "$n" <<< "$passed_again" && ! grep -qxF -- "$n" <<< "$failed_again"; then
    flaky="${flaky:+$flaky$'\n'}$n"
  else
    still="${still:+$still$'\n'}$n"
  fi
done <<< "$failed"

printf '%s\n' "$flaky" | sed '/^$/d' > "$results/flaky.txt"

title="$(basename "$results")"
{
  if [[ -n "$flaky" ]]; then
    echo "### Flaky tests ($title)"
    echo
    echo "These tests failed, then passed on the one re-run. They do not fail the job; fix or quarantine them."
    echo
    printf '%s\n' "$flaky" | sed 's/^/- `/; s/$/`/'
    echo
  fi
  if [[ -n "$still" ]]; then
    echo "### Failed tests, also on the re-run ($title)"
    echo
    printf '%s\n' "$still" | sed 's/^/- `/; s/$/`/'
    echo
  fi
} | emit_summary

if [[ -n "$flaky" ]]; then
  while IFS= read -r n; do
    echo "::warning title=Flaky test::$n failed, then passed on the re-run ($title)"
  done <<< "$flaky"
fi

if [[ -n "$still" ]]; then
  echo "==> test-retry: still failing after the re-run:"
  printf '  %s\n' $still
  exit "$([[ $retry_code -ne 0 ]] && echo $retry_code || echo $code)"
fi
if [[ $retry_code -ne 0 ]]; then
  echo "==> test-retry: the re-run failed (exit $retry_code) without a failed test"
  exit $retry_code
fi
echo "==> test-retry: flaky test(s) passed on the re-run; result is green"
exit 0

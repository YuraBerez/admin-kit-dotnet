#!/usr/bin/env bash
# The full local gate, the same steps as CI: restore, build (Release, warnings are errors),
# format check, unit and integration tests, the coverage gate (minimum and baseline,
# scripts/check-coverage.sh), pack, and the content check when
# FORBIDDEN_PATTERNS is set. Output is quiet; a failed step prints the tail of its log.
#
# Usage: scripts/check.sh [--verbose]
# The integration tests start PostgreSQL and SQL Server in Docker (Testcontainers), so Docker must
# run. The SQL Server 2019 image is linux/amd64 only: on an arm64 computer set
# ADMINKIT_TEST_MSSQL_IMAGE (for example to a 2022 image) if it does not start under emulation.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

verbose=false
[[ "${1:-}" == "--verbose" ]] && verbose=true

# Docker Desktop on macOS can keep its socket out of the default path.
if [[ -z "${DOCKER_HOST:-}" && ! -S /var/run/docker.sock && -S "$HOME/.docker/run/docker.sock" ]]; then
  export DOCKER_HOST="unix://$HOME/.docker/run/docker.sock"
fi

export DOTNET_NOLOGO=true DOTNET_CLI_TELEMETRY_OPTOUT=true
solution=AdminKit.slnx
log_dir="$(mktemp -d)"
cov_dir="$log_dir/coverage"
trap 'rm -rf "$log_dir"' EXIT

step() {
  local name="$1"; shift
  local log="$log_dir/${name// /-}.log"
  local start=$SECONDS
  if $verbose; then
    echo "==> $name"
    if ! "$@" 2>&1 | tee "$log"; then
      echo "FAIL: $name"; echo "✘ check failed"; exit 1
    fi
  elif ! "$@" >"$log" 2>&1; then
    echo "✘ $name ($((SECONDS - start)) s)"
    tail -40 "$log"
    echo "✘ check failed"
    exit 1
  fi
  echo "✔ $name ($((SECONDS - start)) s)"
}

step "restore" dotnet restore "$solution"
step "build" dotnet build "$solution" --no-restore -c Release
step "format" dotnet format "$solution" --no-restore --verify-no-changes --severity warn
step "unit tests" dotnet test tests/AdminKit.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Tests"
step "billing tests" dotnet test tests/AdminKit.StoreBilling.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.StoreBilling.Tests"
step "files tests" dotnet test tests/AdminKit.Files.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Files.Tests"
step "feature flags tests" dotnet test tests/AdminKit.FeatureFlags.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.FeatureFlags.Tests"
step "quiz tests" dotnet test tests/AdminKit.Quiz.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Quiz.Tests"
step "challenges tests" dotnet test tests/AdminKit.Challenges.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Challenges.Tests"
step "mcp tests" dotnet test tests/AdminKit.Mcp.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Mcp.Tests"
step "mcp threat-model tests" dotnet test tests/AdminKit.Mcp.IntegrationTests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Mcp.IntegrationTests"
step "azure blob tests" dotnet test tests/AdminKit.Files.AzureBlob.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Files.AzureBlob.Tests"
step "s3 tests" dotnet test tests/AdminKit.Files.S3.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Files.S3.Tests"
step "integration tests" dotnet test tests/AdminKit.IntegrationTests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.IntegrationTests"
step "sql server tests" dotnet test tests/AdminKit.SqlServer.IntegrationTests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.SqlServer.IntegrationTests"
step "sqlite tests" dotnet test tests/AdminKit.Sqlite.IntegrationTests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Sqlite.IntegrationTests"
step "identity tests" dotnet test tests/AdminKit.Identity.Tests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.Identity.Tests"
step "package tests" dotnet test tests/AdminKit.PackageTests --no-build -c Release --collect:"XPlat Code Coverage" --results-directory "$cov_dir/AdminKit.PackageTests"
step "coverage" scripts/check-coverage.sh "$cov_dir"
step "pack" dotnet pack "$solution" --no-build -c Release -o "$log_dir/artifacts"

if [[ -n "${FORBIDDEN_PATTERNS:-}" ]]; then
  step "content check" scripts/check-content.sh
else
  echo "- content check skipped (FORBIDDEN_PATTERNS is not set)"
fi

echo "✔ check passed"

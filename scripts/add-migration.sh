#!/usr/bin/env bash
# Adds an AdminKit migration for each provider (ADR-0012): PostgreSQL, SQL Server and SQLite.
# A model change needs all three, with the same name, in one pull request. The script makes the
# migration classes internal, moves the constant arrays and the seed rows into the forms that the
# analyzers accept (scripts/fix-migration.py) and runs dotnet format. Read each new file: raw SQL
# (triggers, guards) is never generated.
#
# Usage: scripts/add-migration.sh <Name>
set -euo pipefail

name="${1:?Usage: scripts/add-migration.sh <Name>}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

dotnet tool restore >/dev/null
for pair in PostgreSql:postgresql SqlServer:sqlserver Sqlite:sqlite; do
  project="${pair%%:*}"
  provider="${pair##*:}"
  before="$(ls "src/AdminKit.$project/Migrations")"
  dotnet ef migrations add "$name" --project "src/AdminKit.$project" --startup-project tools/AdminKit.DesignHost \
    --context AdminKitDbContext --output-dir Migrations --namespace AdminKit.Data.Migrations -- --provider "$provider"
  # The tools put the snapshot in the folder of its namespace; keep it next to the migrations.
  if [[ -d "src/AdminKit.$project/AdminKit" ]]; then
    mv "src/AdminKit.$project/AdminKit/Data/Migrations/AdminKitDbContextModelSnapshot.cs" "src/AdminKit.$project/Migrations/"
    rm -rf "src/AdminKit.$project/AdminKit"
  fi
  for file in "src/AdminKit.$project/Migrations/"*_"$name".cs; do
    grep -qxF "$(basename "$file")" <<<"$before" || python3 scripts/fix-migration.py "$file"
  done
done

dotnet format AdminKit.slnx
echo "Added migration $name for PostgreSQL, SQL Server and SQLite. Review the files, then run scripts/check.sh."

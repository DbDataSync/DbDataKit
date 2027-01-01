#!/usr/bin/env bash
# Builds and runs the test projects of Sync's engine and drivers. They live in Shared/tests (xunit v3 on Microsoft.Testing.Platform), and their
# integration tests need Sync's test engines (testenv: both SQL Servers, the PostgreSQL with logical decoding, MySQL, MariaDB, Oracle), so Sync's
# CI runs them rather than the shared libraries' job, which leaves them out (.github/workflows/_shared.yml, SYNC_TESTS).
# One project at a time: they share testenv's SQL Server, and server-scoped changes made in parallel deadlock (error 1205).
# Usage: DbDataSync/scripts/shared-tests.sh <Debug|Release> [test options...], for example
#   DbDataSync/scripts/shared-tests.sh Release --filter-not-trait "Category=Integration"
# Each project's build follows the last; a project whose filter matches no test passes (exit code 8 is ignored).
set -uo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")/../../Shared"
config="$1"
shift
projects=(Engine State Verification Drivers.MsSql Drivers.Postgres Drivers.MySql Drivers.Oracle Drivers.DuckDb Drivers.ArrowFlightSql Drivers.Jdbc)
status=0
for project in "${projects[@]}"; do
  path="tests/DbDataKit.Sync.$project.Tests"
  echo "::group::DbDataKit.Sync.$project.Tests"
  if dotnet build "$path" -c "$config" -nologo -v q; then
    dotnet test --project "$path" --no-build -c "$config" --ignore-exit-code 8 "$@" || status=1
  else
    status=1
  fi
  echo "::endgroup::"
done
exit $status

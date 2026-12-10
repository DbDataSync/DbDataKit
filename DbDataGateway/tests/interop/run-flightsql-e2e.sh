#!/usr/bin/env bash
# The shared Flight SQL client (DbDataKit.Connections.FlightSql) against a real `dbdatakit-gateway server` in front of SQL Server and DuckDB (plan 13, A18).
#
# Needs: the .NET SDK, curl, psql, a SQL Server connection string in DBDATAKIT_TEST_MSSQL and a PostgreSQL for the gateway's state in DBDATAKIT_TEST_POSTGRES_HOST,
# _PORT, _USER and _PASSWORD (testenv/testenv.sh up mssql postgres; eval "$(testenv/testenv.sh env dbdatakit)").
# Builds the gateway, starts it on a free port with a throwaway data directory, a state database of its own and a writable DuckDB file, waits for it to be ready, runs DbDataKit.Connections.FlightSql.Tests
# with DBDATAKIT_TEST_E2E_* set (so its end-to-end class runs and may not skip), and stops the gateway.
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../../.." && pwd)"
config="${CONFIGURATION:-Release}"
: "${DBDATAKIT_TEST_MSSQL:?set DBDATAKIT_TEST_MSSQL to a SQL Server connection string (eval \"\$(testenv/testenv.sh env dbdatakit)\")}"
: "${DBDATAKIT_TEST_POSTGRES_HOST:?set DBDATAKIT_TEST_POSTGRES_HOST, _PORT, _USER and _PASSWORD to the PostgreSQL that keeps the state of the gateway (eval \"\$(testenv/testenv.sh env dbdatakit)\")}"
port="${DBDATAKIT_TEST_E2E_PORT:-18815}"
user=e2e

dotnet build "$root/DbDataGateway/src/DbDataGateway.Server" -c "$config" --nologo -v q
dll="$(ls "$root"/DbDataGateway/src/DbDataGateway.Server/bin/"$config"/net*/dbdatakit-gateway.dll | head -1)"

tmp="$(mktemp -d)"
gateway_pid=""
state_db=""
state_sql() { PGPASSWORD="$DBDATAKIT_TEST_POSTGRES_PASSWORD" psql -h "$DBDATAKIT_TEST_POSTGRES_HOST" -p "${DBDATAKIT_TEST_POSTGRES_PORT:-5432}" -U "${DBDATAKIT_TEST_POSTGRES_USER:-postgres}" -d postgres -v ON_ERROR_STOP=1 -qc "$1"; }
cleanup() {
  status=$?
  if [ -n "$gateway_pid" ]; then
    kill "$gateway_pid" 2>/dev/null || true
    # the gateway writes its state and log while it shuts down: remove the directory only after it has gone (bounded wait, then a hard stop)
    for _ in $(seq 1 20); do kill -0 "$gateway_pid" 2>/dev/null || break; sleep 0.5; done
    kill -9 "$gateway_pid" 2>/dev/null || true
    wait "$gateway_pid" 2>/dev/null || true
  fi
  if [ "$status" -ne 0 ] && [ -f "$tmp/gateway.log" ]; then echo "---- gateway log ----"; tail -n "${DBDATAKIT_TEST_E2E_LOG_LINES:-60}" "$tmp/gateway.log"; fi
  rm -rf "$tmp" || { sleep 2; rm -rf "$tmp" || true; }   # a leftover temp directory is not a failure of the test
  if [ -n "$state_db" ]; then state_sql "DROP DATABASE IF EXISTS $state_db WITH (FORCE)" || true; fi   # nor is a database left on the test engine
  exit "$status"
}
trap cleanup EXIT

# the gateway's state is on PostgreSQL or SQL Server: a database of its own on the test PostgreSQL, its password a reference to the variable that holds it
state_db="flightsql_e2e_$(date +%s)_$$"
state_sql "CREATE DATABASE $state_db"
export DBDATAKIT_STATE_GATEWAY_ENGINE=postgres
export DBDATAKIT_STATE_GATEWAY_CONNECTION="Host=$DBDATAKIT_TEST_POSTGRES_HOST;Port=${DBDATAKIT_TEST_POSTGRES_PORT:-5432};Username=${DBDATAKIT_TEST_POSTGRES_USER:-postgres};Password=env:DBDATAKIT_TEST_POSTGRES_PASSWORD;Database=$state_db"
export DBDATAKIT_TEST_POSTGRES_PASSWORD

export DBDATAKIT_Gateway__SchemaVersion=2
export DBDATAKIT_DATA_GATEWAY="$tmp"
export DBDATAKIT_Gateway__FlightSql__Listen="https://127.0.0.1:$port"
export DBDATAKIT_Gateway__DataSources__duck__Provider=duckdb
export DBDATAKIT_Gateway__DataSources__duck__ConnectionString="Data Source=$tmp/e2e.duckdb"
export DBDATAKIT_Gateway__DataSources__duck__AllowWrites=true
# who may use a data source is a matter of the identity home's groups (P13); the e2e user is a service account of the home, so the sources are open to everyone
export DBDATAKIT_Gateway__DataSources__duck__Everyone=true
export DBDATAKIT_Gateway__DataSources__mssql__Everyone=true
export DBDATAKIT_Gateway__DataSources__mssql__Provider=sqlserver
export DBDATAKIT_Gateway__DataSources__mssql__ConnectionString="$DBDATAKIT_TEST_MSSQL"

# the e2e user: a service account of the identity home (in the gateway's state, under the data directory) and its personal access token, which is the password
dotnet "$dll" identity service-account-add --name "$user" --repo "$tmp" >/dev/null
password="$(dotnet "$dll" identity token-create --account "$user" --name e2e --repo "$tmp" | grep -o 'ddk_[A-Za-z0-9_-]*' | head -n 1)"
[ -n "$password" ] || { echo "no token was made for the e2e service account"; exit 1; }

dotnet "$dll" server run >"$tmp/gateway.log" 2>&1 &
gateway_pid=$!

for _ in $(seq 1 60); do
  if curl -ksf --http2 "https://127.0.0.1:$port/health/ready" >/dev/null 2>&1; then ready=1; break; fi
  kill -0 "$gateway_pid" 2>/dev/null || { echo "the gateway exited before it was ready"; exit 1; }
  sleep 1
done
[ "${ready:-0}" = 1 ] || { echo "the gateway was not ready after 60 s"; exit 1; }

export DBDATAKIT_TEST_E2E_ADDRESS="https://127.0.0.1:$port"
export DBDATAKIT_TEST_E2E_USER="$user"
export DBDATAKIT_TEST_E2E_PASSWORD="$password"
export DBDATAKIT_TEST_E2E_REQUIRED=true
cd "$root/Shared"
dotnet test --project tests/DbDataKit.Connections.FlightSql.Tests -c "$config" "$@"

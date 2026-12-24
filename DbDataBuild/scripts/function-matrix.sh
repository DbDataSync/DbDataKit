#!/usr/bin/env bash
# The function matrix (docs/research/function-matrix.md): every function the shipped DuckDB lists, run through the tool's own pipeline (lowering, target rules,
# matrix lint, transpile) for SQL Server and PostgreSQL and, for what lowers, on the real engines against DuckDB's answer.
#   scripts/function-matrix.sh [outdir]      outdir defaults to docs/research; writes function-matrix*.csv and function-matrix-meta.txt, then the report
# Needs the engines (testenv/testenv.sh up mssql postgres) and the polyglot library (../scripts/fetch-polyglot.sh). Takes about ten minutes. Set DDB_FUNCTION_MATRIX_ONLY=age,round
# (a comma list of function names) for a quick look at a few functions; the report is not regenerated then.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"
OUT="${1:-docs/research}"
if [ -z "${DBDATAKIT_TEST_MSSQL:-}" ] || [ -z "${DBDATAKIT_TEST_POSTGRES:-}" ]; then
  eval "$(../testenv/testenv.sh env dbdatabuild)"
fi
[ -n "${DBDATAKIT_TEST_MSSQL:-}" ] && [ -n "${DBDATAKIT_TEST_POSTGRES:-}" ] || { echo "start the engines first: testenv/testenv.sh up mssql postgres" >&2; exit 1; }
mkdir -p "$OUT"
DDB_FUNCTION_MATRIX_OUT="$(cd "$OUT" && pwd)" dotnet test tests/DbDataBuild.Tests.Conformance --filter "FullyQualifiedName~FunctionMatrixRun" --logger "console;verbosity=normal"
if [ -z "${DDB_FUNCTION_MATRIX_ONLY:-}" ]; then
  python3 scripts/function-matrix-report.py "$OUT"
fi

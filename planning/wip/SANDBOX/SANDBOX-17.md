# SANDBOX-17: Build calls polyglot-sql through DbDataKit.Sql.Polyglot directly

## Built so far

- nothing yet: branch started from origin/next (102dd38e6)

## Defaults

- `TranspileOne` (transpile one statement, fail with status 5 on more than one) moves from Build's facade to the shared `PolyglotSql`,
  since Build calls it in about forty places and the Runner can use it too. Example: Build's renderer calls
  `PolyglotSql.TranspileOne("SELECT a FROM t LIMIT 10", "duckdb", "tsql")` and gets `SELECT TOP 10 a FROM t`.

## Open questions

- none

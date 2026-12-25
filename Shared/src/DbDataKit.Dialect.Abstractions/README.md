# DbDataKit.Dialect.Abstractions

Contract package for Plan 05. No dependencies. Everything else (`DbDataKit.Dialect`, Arrow mapping, conformance) builds on it.

## Public contract
- `EngineNames`: the names of the database engines (`sqlserver`, `postgres`, `duckdb`, `odbc`, `flightsql`, `mysql`, `mariadb`, `oracle`, `fabric`, `sqlite`, `snowflake`, `ansi`) as constants, and their aliases (`mssql` and `sql-server` for `sqlserver`; `postgresql`, `pgsql` and `pg` for `postgres`; `duck` for `duckdb`). Connection providers, SQL dialects, Build targets, the Gateway's data sources and the state database all use these names. `EngineNames.Canonical("MSSQL")` is `sqlserver`. Product code compares with these constants and never writes a name as a string of its own: `scripts/check_engine_names.py` fails on a string literal that spells a name or an alias anywhere under a `src` folder except `EngineNames.cs`. `PostgresDefaults` (the database and superuser named `postgres`) and `PolyglotDialectNames` (polyglot-sql's `postgresql`) are in the same file for the same reason.
- `ReleaseChannelNames`: the names of the release channels the suite knows, production (`Production`, `prod`) and dev (`Dev`, `dev`), and `IsProduction(channel)`. A Runner's channels, a bindings file, the definitions a server publishes and the channel a request is served from all compare with it. It is here for the same reason as `EngineNames`: the state library, the connections library, the serving contract and the Runner all need the name, and this library brings nothing else with it. The screens use `PRODUCTION`, `DEV` and `isProduction` from `@dbdatakit/shell`, which spell the same names.
- `EngineId` (normalised lower-case string), `EngineVersion` (comparable, tolerant `TryParse`), `EngineCaps` flags (capability queries instead of `engine == "x"`).
- `CanonicalType(Kind, Length, Precision, Scale, Unicode, TimeZone, Unsigned)` with a canonical text form (`string(unicode,50)`, `decimal(18,2)`, `timestamp(tz,6)`, `int64(unsigned)`) that round-trips through `Parse`/`ToString`. Null length on String/Binary means unbounded.
- `TypeMapping<T>(Result, Fidelity, Note)`; `Fidelity` is `Exact | Widened | Lossy | Unmappable`. Any non-Exact outcome carries a note; nothing coerces silently.
- `ISqlDialect`: `Quote`/`QuoteQualified` (always double the closer), quote-aware `SplitQualifiedName`, `IsSafeUnquoted`/`ValidateName`, `ParameterStyle`/`ParameterName`, `RowLimit(LimitOffset|OffsetFetch|TopN, tieSafe)` returning a `RowLimitFragment` (select prefix + suffix), `Literal(value, CanonicalType)`, `ColumnType` (canonical to native), `ToCanonical` (native to canonical), `Identifiers` rules, `Syntax` lexical flags and `ReadOnly` deny lists.

## Decisions
- Timestamp-with-zone is `Timestamp` + `TimeZone = true` (no separate kind); `Guid` is the one uuid kind.
- `Interval` and `List` are opaque; `Unmappable` is a kind so a plan can report the column rather than guess.
- Syntax flags (`SqlSyntax`) live here so the lexer, literal escaping and quoting agree on one description of an engine.
- The row-limit style is chosen by the caller; a dialect lists what it supports (`SupportedRowLimitStyles`) and rejects the rest. `tieSafe` is honoured only where the engine can do WITH TIES; the returned fragment says whether it was.

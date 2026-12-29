# DbDataKit.Sql.Polyglot

The suite's SQL parser and transpiler: a managed facade over the native library of
[polyglot-sql](https://github.com/tobilg/polyglot) (`polyglot_sql_ffi`), and a statement classifier built on it.

- `PolyglotSql` parses SQL into polyglot's JSON AST, transpiles between dialects, formats, validates and analyses a query. It never throws on
  SQL the engine cannot read: the result has a status and the engine's message. The calls take polyglot's dialect names (`duckdb`, `tsql`,
  `postgresql`, `mysql`, `oracle`, `fabric`). `TranspileOne` transpiles a text that holds one statement and returns its SQL; a text with two or
  more statements fails with status 5.
- `PolyglotStatementParser` is an `ISqlParser` for `DbDataKit.Dialect`'s `ReadOnlyPolicy`. It gives the kind of each statement, and a
  statement that reads at its root is still a write when any part of it writes: a data-modifying common table expression, `select ... into`,
  a row lock (`for update`, `for share`), or a sequence advanced or set (`next value for`, `nextval`, `setval`). A text it cannot parse gives
  null, and the policy refuses it.

```csharp
var decision = ReadOnlyPolicy.Check("select nextval('order_ids')", DialectCatalog.For(new EngineId("duckdb")), new PolyglotStatementParser());
// decision.Allowed is false: the parser did not classify it as a single SELECT
```

## The native library

The release is pinned in `polyglot.pin` at the root of the repository (version, upstream commit and the archive hashes). `scripts/fetch-polyglot.sh`
downloads it into `.polyglot/<rid>/` at the root, and this project copies what is there beside every program that references it, as
`runtimes/<rid>/native/libpolyglot_sql_ffi.so` (or `polyglot_sql_ffi.dll` on Windows). The library looks for it, in order, at the path in
`DBDATAKIT_BUILD_POLYGLOT_PATH`, beside the program, and under `runtimes/<rid>/native/`, then where the operating system looks. `PolyglotSql.IsAvailable()` says whether it loads, and a call with no library throws `PolyglotLibraryMissingException`, which names the library and the fix.

```
scripts/fetch-polyglot.sh          # this machine's platform
scripts/fetch-polyglot.sh all      # linux-x64 and win-x64, for a release
```

The tests of this library fail when the library is missing and `DBDATAKIT_TEST_REQUIRE_POLYGLOT=true` is set (CI sets it), and skip otherwise.

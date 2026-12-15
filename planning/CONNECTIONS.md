# CONNECTIONS: connection kinds, their forms and their tests

## Goal

Every kind of connection the suite can use (databases, files, HTTP, and the kinds that come later) has a form in the console to make and edit it, a
**Test** that signs in and tries what the binding allows, and a channel rule that never lets a non-production channel reach production's connection.
Each kind is proven against a real system before it is called supported.

## What exists today

- Connection kinds in `connection/2` (`DbDataKit.Connections.*`): the databases, `http`, `model-provider`, SFTP, FTPS, SCP, SMB, S3 and Azure Blob
- The `smb` kind reaches a share by its UNC path as the Windows account a service runs as, so it works only on Windows. From the Linux containers it waits for the open design "SMB from the containers" in KERBEROS (the owner accepts less SMB support while the containers land, 2026-12-06).
  (`docs/integrations.md`).
- A binding names the connection a slot uses in a channel; a Runner task in a non-production channel uses that channel's connection or is refused
  (`docs/integrations.md`, section 8).
- SANDBOX holds the designs for hosted connections, connectors as packages and their connection conformance suites.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CONNECTIONS-1 | The console's connection form per kind, with **Test**: the fields of the kind (an SFTP connection's host, user, key and host-key pin; a Kerberos account where the kind signs in with one, KERBEROS-2; the ODBC proxy's source, ODBCPROXY-4), and a Test that signs in and lists, reads or queries what the binding allows | none | M | Playwright: the SFTP form's Test signs in and lists a folder; a wrong key shows the classified failure |
| CONNECTIONS-2 | A delivery channel of the console (a webhook, an email) in a non-production channel uses that channel's connection or is refused, also when its file is edited by hand, as Runner tasks already are | none | S | a delivery in `test` with no binding for `test` is refused naming the slot; it never uses `prod`'s connection |
| CONNECTIONS-4 | The secrets overview of a Workspace project's connections (decided 2026-11-12, not built): every secret reference of the project, where it is bound, whether the target holds it (read by the control service from the Runner, never by the Workspace service); the Sync parameter form picks a `Secret` parameter's reference from it (today the person types `secret:<name>`) | none | S | vitest and a Playwright story: a project with three references shows each with its binding and state |

## Needs from other subjects

- SANDBOX: hosted connections and connectors as packages; this subject's kinds become connectors there.

## Shared areas touched

- `DbDataKit.Connections.*`, the console's connection screens (`Shared/web/console`), `DbDataKit.Delivery`, `docs/integrations.md`.

## Proposed decisions

### CONNECTIONS-P1: the engine names live in `DbDataKit.Dialect.Abstractions` (default, awaiting the owner)

A developer adds a new place that switches on the engine of a connection. They write `EngineNames.SqlServer` and add a reference to
`DbDataKit.Dialect.Abstractions`, the library that already holds `EngineId` and depends on nothing. The state library, the host and the Runner's
limits now reference it too.

- A (built): `EngineNames` in `DbDataKit.Dialect.Abstractions`. Every library can take it without new dependencies.
- B: `EngineNames` in `DbDataKit.Connections.Abstractions`, as the example in `docs/code-standards.md` ("the connections library") says today. It is where a connection's engine is read, but it brings `DbDataKit.Config`,
  `DbDataKit.Secrets.Abstractions` and the quality library into the state library and the host, which do not need them today.

Recommendation: A, and the example in `docs/code-standards.md` then names `DbDataKit.Dialect.Abstractions`.

### CONNECTIONS-P2: the state refuses every alias, not only `mssql` (default, awaiting the owner)

An operator's `server.yaml` says `state: engine: postgresql`. Before, the state took it as PostgreSQL. Now the service stops with
`server.yaml: state.engine: The state engine 'postgresql' is not a name the state takes: write 'postgres'.` The same holds for `sql-server`, `pgsql`
and `pg`, in `state:` sections, `host.yaml`, the console's state connections and `--engine`. A connection file still takes every alias.

- A (built): the state takes only the names (`sqlite`, `sqlserver`, `postgres`) and refuses each alias naming the name to write. One spelling of the
  state engine in every settings file.
- B: refuse only `mssql` and keep taking `postgresql` and the others as before.

Recommendation: A.

### CONNECTIONS-P3: what `check_engine_names.py` reads (default, awaiting the owner)

A developer writes `if (engine == "postgres")` in `DbDataRunner/src/...`. The check fails naming the file, the line and `EngineNames.Postgres`. The same
line in a test project, in a project whose name has a `.Testing` part (a library of test helpers), in a spike or in a tool under `tools/` passes the
check; tests use the constants by convention. TypeScript in `Shared/web` is not read: the console's state screen spells `sqlserver` and `postgres`
in its own code.

- A (built): C# under a `src` folder, test-helper libraries, spikes and tools left out, a case-sensitive exact match.
- B: also TypeScript, with a shared module of engine names for the web apps. It is a task of its own: it adds a module the web apps share and
  changes code outside this subject's products.

Recommendation: A now, B as a task of its own if the web apps grow more engine switches.

### CONNECTIONS-P4: strings spelled like an engine name that mean something else (default, awaiting the owner)

PostgreSQL's default database and superuser are both called `postgres`; the SQL parser calls its PostgreSQL dialect `postgresql`. The Gateway's
Flight SQL module is called `flightsql`, its ODBC metadata mode `odbc`, and the DuckDB library id `duckdb`. The check cannot tell these from an
engine name.

- A (built): `PostgresDefaults` (database, superuser) and `PolyglotDialectNames` (the parser's `postgresql`) sit in the same file as `EngineNames`;
  the Gateway's module, metadata mode and library id use the engine constants, since they are named after the engine.
- B: give each its own constant in its own library and let the check skip those constants by name, which is an exception list.

Recommendation: A.

### CONNECTIONS-P5: what `git grep -w '"mssql"'` still finds (default, awaiting the owner)

Besides the alias table and the refusal's tests, the word is left where it is not the state's or a connection's engine name:

- the testenv compose profile `mssql` (`TestStateEngines`, `DatabaseConnectorTests`) and its variable `DBDATAKIT_TEST_MSSQL_ODBC`;
- the names of test connections and data sources that happen to be `mssql` (`CrossEngineReplicationTests`, `GatewayEndToEndTests`,
  `EvaluationEngines`);
- Sync's own dialect label `mssql` (`SharedDialectQuotingTests`) and the benchmark tool's provider prefix;
- the test harness takes `mssql` for `DBDATAKIT_TEST_STATE_ENGINE` and `TestEngines.For`, as an alias of `sqlserver`, so existing CI variables
  keep working;
- the ci-lessons, ci-flakes and release-notes entries that quote old test names.

- A (built): leave these; the word names a container profile, a test's own data or a quoted history.
- B: also rename the testenv profile to `sqlserver` and the test data names. It touches `testenv/`, every CI workflow and the docs that start
  testenv, and is a task of its own.

Recommendation: A.

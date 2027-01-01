# Building DbDataSync from source

[DbDataSync](../README.md) · [Install](install.md) · [Configuration](configuration.md) · [Getting started](getting-started.md) · [Replication concepts](replication-concepts.md) · [Drivers and libraries](drivers-and-libraries.md) · **Building from source**

This is for working on DbDataSync itself — contributing, running the dev loop, or building it rather
than installing the packaged CLI. If you just want to run DbDataSync, see [Install](install.md)
instead; nothing here is needed for that.

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Docker](https://www.docker.com/) (for the test engines)

## 1. Start the test engines

DbDataSync has no compose file of its own: its databases are profiles of the repository's one test-engine environment,
`testenv/docker-compose.yml`, started with `testenv/testenv.sh` from the repository root (a bash script; on Windows use Git Bash or WSL).

```sh
testenv/testenv.sh up mssql mssql-target postgres-logical
```

This starts two independent SQL Server containers — `dbkit-test-mssql` (`localhost,14330`, with SQL Server Agent on, which change data
capture needs) and `dbkit-test-mssql-target` (`localhost,14331`) — so a local replication genuinely crosses two database server instances,
not just two databases on one shared instance. The third is PostgreSQL with `wal_level=logical` and the wal2json plugin
(`dbkit-test-postgres-logical`, `localhost:15433`, user `dbdatasync`), which the Postgres logical-decoding reader needs; the plain
`postgres` profile on 15432 that the other products test against does not have it. MySQL (13306), MariaDB (13307) and Oracle
(15210, service `FREEPDB1`) are the profiles `mysql`, `mariadb` and `oracle`; `up` with no names starts every engine.

Every engine uses the password `DbKit_Test_Pw1` (set `DBDATAKIT_TEST_PASSWORD` before `up` to change it; it is read when the containers
are created) and the users `sa`, `root`, `dbdatasync` (PostgreSQL) and `dbkit` (Oracle). Nothing is kept between runs: `testenv/testenv.sh
down` removes the containers and their data, and every test creates its own databases and tables. `up` waits for each engine's health
check.

The tests read where the engines are from `DBDATAKIT_TEST_*` variables; print them for what is running and load them into your shell:

```sh
eval "$(testenv/testenv.sh env dbdatasync)"
```

(`testenv/testenv.sh env dbdatasync --dotenv >> "$GITHUB_ENV"` in a GitHub Actions job.) Without them the tests use literal defaults, the
values of the old `DbDataSync/docker-compose.yml`: password `DbDataSync_Test_Pw1`, PostgreSQL on 15432. Those no longer match the shared
engines (password `DbKit_Test_Pw1`, PostgreSQL on 15433, Oracle user `dbkit`), so run the suites after the `eval` above. The variables:
`DBDATAKIT_TEST_MSSQL` (14330), `_MSSQL_TARGET` (14331), `_POSTGRES_LOGICAL` and `_POSTGRES_LOGICAL_JDBC_URL` (15433), `_MYSQL`, `_MARIADB`,
`_ORACLE` (each a connection string; the names of the suite are in `docs/testing-environment.md`).

## 2. Build the solution

```sh
dotnet build
```

`DbDataSync.Cli` builds `dbdatasync`; `DbDataSync.TaskRunner` builds the engine's program `dbdatasync-runtime` (the engine is the shared library
`DbDataKit.Sync.Engine`), whose output is the package `dbdatasync-runtime` a Runner
runs (`scripts/runtime-manifest.sh` prints its manifest). To run a replication end to end, write the package with `dbdatasync package publish --to runner --out
<directory>` and send it to a Runner of your own (`dbdatakit-runner server run`, see the Runner's README) with the Runner client library
(`RunnerPublishClient` in `DbDataKit.Runner.Client`), as the console's servers suite does (`DbDataKit/tests/DbDataKit.Server.Servers.Tests`,
`SyncOnRunner`). The command line itself never sends a package to a Runner.

## Running the tests

```sh
dotnet test --filter "Category!=Integration"   # the command line's tests: fast, no external dependencies
dotnet test --filter "Category=Integration"    # needs the engines from step 1 and the eval of `testenv.sh env dbdatasync`
```

The engine's and drivers' tests are in `Shared/tests` and run on Microsoft.Testing.Platform, from the `Shared` folder:

```sh
dotnet test --project tests/DbDataKit.Sync.Engine.Tests --filter-not-trait "Category=Integration"
dotnet test --project tests/DbDataKit.Sync.Engine.Tests --filter-trait "Category=Integration"   # needs the engines
```

## Repository layout

- `src/DbDataSync.Cli` — the `dbdatasync` command line.
- `src/DbDataSync.TaskRunner` — the program `dbdatasync-runtime` a Runner starts for the replications' tasks: its entry only
  (`Program.cs` runs `SyncRuntime.Options` through the Runner's engine host).
- `../Shared/src/DbDataKit.Sync.*` — the rest of Sync is shared libraries, because the Workspace and the program above both call them. Each
  library's namespace is its assembly's name (`DbDataKit.Sync.Core.Config`, `DbDataKit.Sync.Engine`), Sync's projects reference them with
  `<DbDataKitReference Include="Sync.Engine" />`, and their tests are in `../Shared/tests/DbDataKit.Sync.*.Tests` (xunit v3; the sources
  several test projects link are in `DbDataKit.Sync.TestSupport`):
  - `Sync.Core` — config models, git-backed config store, secrets.
  - `Sync.Engine` — the engine: `RunExecutor` runs one replication's passes, the drain a Runner starts, the jobs of the runtime package
    (`SyncRuntime`) and the composition of the built-in drivers.
  - `Sync.State` — the engine's records (runs, drain requests, batches, positions) kept in a Runner's state. `Sync.Tracking` follows a
    runner-owned replication's units, `Sync.Planning` plans each cycle of a drain, `Sync.Verification` compares a source and a target.
  - `Sync.Drivers.Abstractions` — the driver interfaces and capability discovery.
  - `Sync.Drivers.Generic` — the engine-neutral implementations every driver gets for free: a SQL dialect, a watermark reader, a
    batch-reload reader, a batched-insert staging provider and the `ChangeApply` and delete/insert writers. A new engine's driver is a
    dialect, a connection factory and a catalog.
  - `Sync.Drivers.MsSql` — SQL Server, with its own faster implementations (Change Tracking reader, `SqlBulkCopy` staging, MERGE writers)
    alongside the generic ones. `Sync.Drivers.Postgres`, `Sync.Drivers.MySql` and `Sync.Drivers.Oracle` are the other server engines.
  - `Sync.Drivers.DuckDb` — DuckDB: a query source, and a file as a target through the generic staging table (its ordinal numbered by the
    sequence of its own, `main.dbdatakit_staging_ordinal_<unique>`, which the staging provider makes and drops with the table) and the `ChangeApply` and `DeleteInsert`
    writers.
  - `Sync.Drivers.ArrowFlightSql` and `Sync.Drivers.Jdbc` — a source over Arrow Flight SQL, and a JDBC driver run through IKVM. The JDBC driver is
    built only when turned on (`-p:SkipJdbc=false`; [testing-environment.md](../../docs/testing-environment.md#building-with-jdbc-skipjdbc)).
  - `Sync.Drivers.Descriptor` — reading a `driver.yaml`, the library behind it (`DriverDescriptorReader.BuildDriver`, `DriverLoader`) and the
    compiler of a `driver.csx` (`DriverScriptHost`).
  - `Sync.Scripting.Abstractions`, `Sync.Scripting` (the script compiler and host, the script test, schema browsing and the opener of a
    configured connection), `Sync.Libraries`, `Sync.Packaging` and `Sync.Provisioning`.
- `tools/DbDataSync.Benchmarks` — `tools/benchmarks`, which measures how much the in-memory shape of a
  change batch costs, through a real `SqlBulkCopy` and through a typed sink. Also not shipped.
- `architecture/` — two tables the tests are checked against: `staging-value-types.md`, which values each engine's
  staging accepts for each column type, and `runner-coverage-matrix.md`, which replication pairs the runner's tests prove.

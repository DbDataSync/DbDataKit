# CI and testing

How the suite's tests and CI are organised. Pitfalls found and fixed are in [ci-lessons.md](ci-lessons.md) (read its "before you push" list before pushing).
Branching and releases are in [releases.md](releases.md).

## What exists

- **One engine catalogue, `testenv/`.** `docker-compose.yml` has a profile per engine, fixed ports, images pinned in one place:
  `mssql`, `mssql-target`, `postgres`, `postgres-logical`, `mysql`, `mariadb`, `oracle` (what a bare `up` starts); `mssql2025`, `spark`,
  `bigquery`, `flight`, `flight-tls` (the slow ones, Build's conformance suite only; `up all` starts them); `mssql2022` and `postgres16`
  (the previous release of each state engine, N-1, left out of a bare `up`). `testenv/testenv.sh` has `up`, `down`, `status`, `env`;
  `testenv/selftest.sh` checks the generation without Docker.
- **Connection variables.** `testenv.sh env <product>` emits canonical `DBDATAKIT_TEST_*` variables for what is running and applies the
  product's mapping file in `testenv/env/` (`dbdatakit`, `dbdatakit-older` for the N-1 engines, `dbdatakit-gateway`, `dbdatasync`, `dbdatabuild`),
  which adds the few names that suite reads and `env` does not print (the State suites' `DBDATAKIT_TEST_SQLSERVER`, the `DBDATAKIT_TEST_REQUIRE_*`
  switches). Every variable of a test, harness or CI step is `DBDATAKIT_TEST_<NAME>` (`docs/testing-environment.md` has the table).
- **Build's engines live in `testenv/`** (SQL Server 2022 and 2025, PostgreSQL, Oracle, Spark, the BigQuery emulator, Arrow Flight with and
  without TLS); `DbDataBuild/scripts/test-engines.sh` is gone.
- **Per-product workflows** in `.github/workflows/`: `shared-ci.yml` (the shared libraries, once, on Linux and Windows, with SQL Server and
  PostgreSQL; a job on the N-1 engines for State and Scheduling; a DAX/SSAS job), `_shared.yml` (its reusable form, which runs the suite as two jobs on each system: the State, Scheduling and Runner tests, and the rest), `dbdatasync-ci.yml`
  (Linux, Windows, `dotnet-integration` on six engines, Playwright), `dbdataproxy-ci.yml` (Linux with SQL Server and the ODBC driver,
  Windows without an engine), `dbdatabuild-ci.yml` (unit on Linux and Windows, runtime package on Linux and Windows, conformance groups on
  SQL Server and PostgreSQL), `dbdatakit-ci.yml`, `dbdatarunner-ci.yml` and `dbdatastore-ci.yml` (SQLite plus an engines job; Linux
  only), `_changes.yml` (a job skipped by it still reports success), `repo-checks.yml`. Every job has a timeout, and every job a pull request
  runs stops within 20 minutes (`ci-lessons.md`, "How long a pull request's jobs may take"); superseded pull request runs are cancelled.
- **Twice a day:** `promotion.yml` moves `test` to the newest commit of `dev` whose CI is green, runs every suite with every leg on `test`
  (Build's full conformance included), and fast-forwards `main` to that commit when they all pass (`ci-lessons.md`, "The promotion run"). `dbdatabuild-conformance-full.yml` is also called by `dbdatabuild-release.yml`,
  which `suite-release.yml` calls.
- **The MSI install tests run only by hand.** `dist-msi-ci.yml` installs, upgrades and removes each product's MSI on a Windows runner and pairs
  the console with a Runner. Nothing starts it automatically: Pull request and Promotion do not call it, and a pull request that changes an MSI file
  prints no reminder. Distribution files still builds the MSIs and tests `dist/msi.py` on Linux. After a change to how an MSI is made or installed, start it on the branch with `gh workflow run dist-msi-ci.yml --ref <branch>`
  (`ci-lessons.md`, "Workflow files").
  Its Gateway package comes from the Gateway's newest stable release (`dbdatakit-gateway/v...`), since that package is built on Windows; until the
  first release under that name exists, the job stops and says so.
- **Playwright:** the console's suite (`DbDataKit.Server.Web.Tests`, 12 specs, which also walks Build and Proxy through the console) and Sync's
  (`DbDataSync.Web.Tests`, 24 specs). Build's own suite (`DbDataBuild.Web.Tests`, 4 specs) is not run in CI: no command starts Build's page. Specs run one at a time in the order of their file names.
- **ODBC:** installed by steps in the workflows (`unixodbc`, `msodbcsql18`); `scripts/install-odbc.sh` does the same on a Debian or Ubuntu machine (a cloud session) and the workflows could call it.
- **`--minimum-expected-tests`:** set in the Proxy, Console, Runner and Store jobs only.
- **`docs/ci-lessons.md`:** the problems already found, how to recognise them, and the "before you push" list.

## Rules

1. **Variable names:** every variable of a test, harness or CI step is `DBDATAKIT_TEST_<NAME>`, one name for one meaning, with no fallback to an old name (`docs/testing-environment.md`).
2. **Which engines gate every push:** SQL Server and PostgreSQL. MySQL, MariaDB, Oracle and the rest run when their code changes (and in the promotion run).
3. **The shared libraries' live tests** gate every pull request that touches them (`Shared/**`, `testenv/`).

## Not built (add a task when it becomes an issue)

A nightly run for the products other than Build, a Windows nightly with a real SQL Server (Express), skipped-test summaries and `--minimum-expected-tests` on every .NET job, engine jobs that fail instead of skipping, a single test-kind vocabulary, and the full engine matrix inside every product's release. They were dropped from the plan on 2026-11-09 because there are enough CI tasks.

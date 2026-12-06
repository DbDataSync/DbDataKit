# CLOUDDEV-8: the development instance on PostgreSQL (work in progress)

## What the development instance uses for PostgreSQL (for CTRIMAGE-4)

Planned and being built; this section is kept current as the work goes.

- The administrator's connection: `DBDATAKIT_TEST_POSTGRES` (an Npgsql connection string of a role that may create roles and databases), the same
  variable the state suites read. On a developer's machine `testenv/testenv.sh up postgres` and `eval "$(testenv/testenv.sh env dbdatakit)"` set
  it (port 15432). In a cloud session the session-start hook sets it (below). No new variable for the administrator.
- In a cloud session the `SessionStart` hook (`scripts/session-start.sh`) starts the machine's PostgreSQL cluster (`pg_lsclusters`: 16/main on
  port 5432 in this environment), sets the `postgres` role's password from `~/.config/dbdatakit/postgres-password` (made once, 0600), and writes
  `DBDATAKIT_TEST_POSTGRES` and its parts `DBDATAKIT_TEST_POSTGRES_HOST`, `_PORT`, `_USER`, `_PASSWORD`, `_DB` (the names `testenv.sh env` prints)
  to `CLAUDE_ENV_FILE`, so every command of the session has them. The password is read from the file when the session's shell reads the line.
- Per checkout: one database `dbdatakit_dev_<checksum of the checkout's path>`, and a login per service, `<database>_console`, `_gateway`,
  `_runner`, `_workspace`, each with CONNECT and CREATE on the database, so each service makes and owns its own schemas
  (`dbdatakit_console_<module>`, `dbdatakit_gateway_main_<module>`, ...: `state init --topology install`, `docs/state-logins.md`).
- The logins' password: `.dev/state/password` (0600), passed to the services as `DBDATAKIT_DEV_STATE_PASSWORD`; their connection strings say
  `Password=env:DBDATAKIT_DEV_STATE_PASSWORD`. `dev-instance.sh` exports it to everything it runs.
- `dev-instance.sh start` with no `DBDATAKIT_TEST_POSTGRES`, or with a server that does not answer, starts nothing and says how to start one.

## Found in this cloud session (2026-12-06)

- `psql`, `pg_ctlcluster`, `pg_lsclusters` are installed (`postgresql-16` 16.15); `postgres` itself is `/usr/lib/postgresql/16/bin/postgres`, not
  on the PATH. One cluster, 16/main, port 5432, down at the session's start; `pg_ctlcluster 16 main start` took 2.4 s as root.
- pg_hba: peer for local sockets, scram-sha-256 on 127.0.0.1 and ::1. `listen_addresses` is the default (localhost).
- pgvector is not installed (`postgresql-16-pgvector` 0.6.0 is a candidate in apt).
- No SQL Server container runs; the Docker daemon is stopped.

## Built so far

Nothing yet.

## Open questions

## Defaults taken

# CODECLEANUP-1: delete the old single-version state path

## Built so far

- `StateDatabase` is built from a `StateLayout` only; the `StateSchema` constructors, `GetSchemaVersion`/`SetSchemaVersion` and the
  null-layout branches are gone. The legacy marker check (`FindLegacySchemaVersion`: `PRAGMA user_version` on SQLite, a `SchemaVersion`
  table on a server) stays, so a database the older structure made is still refused by name.
- Deleted: `StateSchema`, `IdentitySchema`, `NotificationSchema`, the legacy `NotificationStore`, `OneTimeValues`/`OneTimeSchema`, the
  Scheduling `WorkQueueSchema`, `WorkQueueStore`, `RunLockStore`, `JobStateStore`, `JobPauseStore` (their module versions stay, with the
  docs carried over), `StateOpener.Open(..., StateSchema, ...)`, `TestStateDatabase(s).Open(StateSchema)`.
- Tests of the old refusal make an old database with `TestStateDatabase.MakeLegacy(statements)`.

## Not built yet

- build and the state suites on SQLite, SQL Server, PostgreSQL; checks; subject file.

## Choices

- `SnapshotRefusal.Unsupported` and `SnapshotImportRefusal.Unsupported` are removed: every database has a layout, so they can no longer happen.
- Signing in (`SessionAuthRegistration`) now checks that the database has the `identity` module, in place of "has a layout".

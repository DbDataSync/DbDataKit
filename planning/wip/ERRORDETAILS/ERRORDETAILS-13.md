# ERRORDETAILS-13 (branch backup/errordetails-13)

Built so far: the library DbDataKit.Logs (LogBook in logs.db, LogBookProvider, LogSettings).

Not yet: hosting registration, the services, log search, FailureDetailStore removed, tests, docs, formats.json, ui-editors.md.

Choices:
- A new library DbDataKit.Logs, not DbDataKit.Failures: a task's process uses Failures and needs no SQLite.
- The period and the level are a `logs:` section of each service's settings file (keep_days, level), like `telemetry:`.
- Framework loggers (Microsoft.*, System.*) are kept from Warning up unless the level is higher.

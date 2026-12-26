# DbDataKit.Logs

A service's log, kept where an administrator can search it: `logs.db`, a SQLite database beside the service's state file, apart from its state database.

- `LogBook` holds every entry at the level of the service's settings and the detail of every failure, at any level, for the days the settings name
  (14 by default). It is the service's `IFailureDetails`, so `failure show` reads a failure's detail from it, and its `Search` filters by time, level,
  logger and failure id (each indexed) and by text, sorts, and counts by level, logger or hour.
- `LogBookProvider` is the logging provider that writes to it; a failure's entry (`FailureLog`) brings its detail with it.
- `LogSettings` reads the `logs:` section of a settings file (`keep_days`, `level`).
- `LogLevels` (a log's `Levels`) holds the section's level and the levels an administrator sets while the service runs, for the whole service or one
  logger, each for 1 minute to 7 days. Every logging provider reads `LowestFor(logger)` for each entry (the hosting library adds the rule), so a
  level set takes effect at once and ends on its own.

Every text is passed through the process's redactor before it is written.

Design: [docs/error-handling.md](../../../docs/error-handling.md#the-log-a-service-keeps)

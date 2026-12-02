# SEEDS-6 (work in progress)

Built: `SeedTarget.MarkUnchanged` adds `DATALENGTH` of each text column (as `nvarchar(max)` on SQL Server, plain on Fabric) beside the
binary collation. Tests: a trailing space gained and lost, and a varchar target on SQL Server.

Not yet: tests run on SQL Server and PostgreSQL; release note.

Open questions: none.
Defaults: none.

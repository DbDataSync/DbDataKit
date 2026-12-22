# BUILD: Build after its server

## Goal

Build's remaining work as a Workspace project and a Runner package: what its tasks and screens still lack once the Build server is gone. Authoring a
build project in the Workspace is AUTHORING's; the Runner itself is RUNNER's.

## What exists today

- Build's tracking copy on the Runner, its divergences and their resolve, and the console's Tracking page (`docs/ui-editors.md`, the row of Build's
  tracking tables).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| BUILD-1 | Build tracking, the rest, and the effective tracking mode shown per connection and replication; switch-primary as an action | SYNC-5 | M | Playwright: a restored target shows diverged; switch-primary moves the primary and is audited; it refuses while a side is down |

## Open designs

**Later** (the owner, 2026-12-04: "Let's move all of those build items to open design questions for later review"). These four came from Build's
review written before the repositories became one; each still holds in the code.

### The read guard's gaps

What: `Shared/src/DbDataKit.Build.Core/ReadGuard.cs` checks a read statement with a keyword regex after a `Strip` pass that blanks out comments,
string literals and quoted identifiers. `Strip` knows only the doubled quote as an escape, so it does not understand PostgreSQL's `E'...'` strings,
where a backslash escapes a quote: the scanner and the server then disagree on where a string ends, and a `;` or a forbidden keyword can sit in what
the scanner takes for a string. The keyword list also does not block functions that read files or have side effects, such as `pg_read_file`,
`OPENROWSET`, `dblink` and `pg_sleep`.

Why here: the guard runs before every read (`Shared/src/DbDataKit.Build.Execution/ReadSession.cs`) and checks a model's native SELECT text
(`Shared/src/DbDataKit.Build.Models/DeclaredModel.cs`). The read login's permissions are the real enforcement; the guard is the second layer, and
today it can be walked around.

Open questions:

- Close the gaps (`E'...'` strings, a list of refused functions per dialect), or replace the guard with a check on a parsed statement (polyglot or
  DuckDB already parse SQL)?
- If a list of functions, who keeps it complete as dialects are added?

### A hook's risk is what its author says

What: in `Shared/src/DbDataKit.Build.Models/HooksAndIndexes.cs` a hook's `risk` (safe, risky, destructive) is the author's declaration, defaults to
`safe` when left out, and sets the step's risk class in the plan. `IsSafePath` checks the script path as text (a project-relative `.sql` path, no
`..`, no drive or absolute path) and does not resolve symbolic links, so a link inside the project can point at a file outside it.

Why here: a hook that drops a table but declares nothing shows in the plan as a safe step, so an approval that trusts risk classes passes it.

Open questions:

- Derive the risk from the hook's statements (at least raise it when a statement drops, truncates or deletes), and keep the author's value only as
  a floor?
- Resolve the script path and refuse one that leaves the project?

### The plan file's hash is not keyed

What: `Shared/src/DbDataKit.Build.Planning/PlanDocument.cs` writes a SHA-256 hash over the plan's content and `Parse` refuses a file whose hash does
not match. The hash has no key or signature, so anyone who can edit the file can recompute it.

Why here: the drift and staleness checks at apply time catch most tampering (a plan edited to change its steps no longer matches the project or the
live database), so this is low priority.

Open questions:

- Should an approved plan be signed, and with whose key (the approver's, or the Runner's that applies it)?

### `token_command` runs a program named in a login value

What: a Flight SQL login value may carry `token_command={...}`, a program the tool runs each time it connects to get a bearer token
(`Shared/src/DbDataKit.Build.Execution/FlightSqlLogin.cs`). Anyone who can set a `DBDATAKIT_BUILD_*_READ` variable can therefore run a program as
the tool's user. `DbDataBuild/docs/operations.md` describes how `token_command` behaves but not this consequence.

Why here: the Gateway already refuses `token_command` and `token_env` for its data sources (`Shared/src/DbDataKit.Connections.FlightSql/FlightSqlProvider.cs`),
because they would run code or read a variable a data source's author chose. Build's own login code accepts both.

Open questions:

- Keep it and document the consequence in `DbDataBuild/docs/operations.md`, or restrict it (refuse it on a Runner, as the Gateway does, or allow it
  only from the command line)?

## Shared areas touched

- `DbDataBuild`, the Runner's tracking routes, the console's Tracking page.

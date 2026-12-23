# SANDBOX-6 (work in progress)

## Built

- The test connector runtime: `TestConnections` in a new library `Shared/src/DbDataKit.Connectors.Hosted`, which also holds the guards moved out of `DbDataKit.Runner.Connectors` so the Workspace can compile tests against it without the Runner engine. A test binds each slot to a fake: a folder or a
  `FakeFileShare` for files, a DuckDB database for a database, `RecordedHttp` for HTTP. The slot opens through the shipped connectors and the
  Runner's guards, and every call is recorded. Tests: `TestConnectionsTests`.

## Not built yet

- The test host: a program run in the Workspace's sandbox that runs an integration's test scripts. The Workspace compiles them; the host runs
  them and writes a result file.
- The integration kind's **Run tests**, with sandbox.missing (refuse naming the setting; allow: a child process, labelled, with an audit row).
- A Sync script's Test in the sandbox, and removing the set's task `script-test`. Waiting on the session: move DbDataSync.Scripting to Shared (A),
  or run the set's runtime program (B).
- Docs: docs/integrations.md ("Testing with connection fakes", Test row), docs/authoring-metadata.md, release notes.

## Choices

- The test connector runtime runs inside the test's own process, in the sandbox. Its fakes hold no secrets and reach no network, so nothing
  crosses back to the Workspace. Example: Ben's test binds `warehouse` to a DuckDB file. His job's `ExecuteAsync` passes the same read-only
  and dry-run checks as on a Runner, and the test reads `connections.Calls` to see what was written.

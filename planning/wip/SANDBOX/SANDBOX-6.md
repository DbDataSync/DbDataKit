# SANDBOX-6 (work in progress)

## Built

- The test connector runtime `TestConnections` in `Shared/src/DbDataKit.Connectors.Hosted`, with the guards moved out of
  `DbDataKit.Runner.Connectors`. The Runner's `Hosted` test job passes against it unchanged.
- `dbdatakit-testhost` (`Shared/src/DbDataKit.Runner.TestHost`), shipped in `testhost/` beside the Workspace (`Shared/build/TestHost.targets`).
- The Workspace operation `test run` (route `POST .../workspaces/{id}/tests`, MCP tool, agent tool) and **Run the tests** on the integration
  panel; `sandbox.missing` refuse and allow, with the audit row `integration.test.unsandboxed`.
- Docs: docs/integrations.md ("Testing with connection fakes", "Running the tests in the sandbox"), docs/sandbox.md, docs/agent-tools.md,
  release note.

## Not built yet

- A Sync script's Test in the sandbox, and removing the set's task `script-test`. Waiting on the session: (A) move DbDataSync.Scripting to Shared,
  recommended; or (B) run the set's runtime program in the sandbox.

## Choices

- The test connector runtime runs inside the test's own process, in the sandbox: its fakes hold no secrets and reach no network, so nothing
  crosses back to the Workspace.
- The Workspace compiles the tests (trusted compile, no execution) and the test host runs them; the request and result files between them are not
  a registered format, like the task host's protocol, because only the server and its own program read them.
- A test run is its own operation, not part of a build, so a Workspace without a sandbox still builds.

# INSTALLER-18 (work in progress)

## Built so far

- The console reads `setup.members` from its `settings.yaml` (`ConsoleSetupMembers`) and its join step writes a join request per member that needs one.
- The compose files: `console-settings.yaml` (mounted read-only as the console's settings), the shared volume `join`, `take-join-request.sh` as the
  Gateway's entry point, `depends_on` the console being healthy; no announcement variables.
- `dist/compose/check.sh` checks the join with nothing typed; docs (install.md "Docker Compose", quickstart.md), release note, ui-editors row.

## Not built yet

- the test run (DbDataKit.Server.Tests) and the compose check run locally

## Open questions

## Defaults taken

- The member takes its request by a shell entry point in the compose file (no new setting on the members).
- A member gets a new request at a console start only when its last token expired unused.
- The members reach the console by its container host name (`hostname: console`).

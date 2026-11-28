# CLI-1 work in progress

## Built so far

- "The commands" in planning/CLI.md: 318 verbs of the seven programs, from each program's help (built locally) and Build's `CommandSpecs.All`;
  keep 154, operation 141, remove 23; callers from a search of the code, workflows, scripts, dist and docs.
- New rows CLI-11 to CLI-14; references to CLI-1 cleared in AGENTTOOLS, PLUGINS, WORKSPACEISOLATION.

## Defaults taken (each becomes a proposal)

- Operation verbs leave their program (CLI-P1). Example: `dbdatarunner tasks pause x` answers with the sentence naming the Tasks screen.
- Build's `help`, `ui terminal`, `project agent-kit` are removed (CLI-P2). Example: `help code DDB-302` becomes a docs page the Workspace links.
- Gateway's `query run` removed, its `semantic` verbs operations, Build's `semantic` removed (CLI-P3).
- Settings changed while a service runs are operations, not keep (CLI-P4). Example: `package require-signatures on`.

## Open questions

- The identity home as a fifth role: added as an open question to "One program for every service".

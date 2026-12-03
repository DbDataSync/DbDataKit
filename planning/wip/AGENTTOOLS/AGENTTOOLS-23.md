# AGENTTOOLS-23 (draft pass, 2026-12-03)

Branch: `backup/draft-console`.

## Built (compiled; `ConsoleConfigRepositoryTests` run and passing, 5 tests; nothing else run)

- `Shared/src/DbDataKit.Config.Git/GitCommitService.cs`: added `GetUncommitted`, `CommitAll`, `Revert` (with `GitRevertConflictException`) and
  the record `UncommittedFile`.
- `DbDataKit/src/DbDataKit.Server/ConsoleConfigRepository.cs`: the console's directory as a git repository, a `.gitignore` that lets in only
  `connections/`, `agents/`, `skills/`, `agent-policy.yml`, `bindings.yml`; a first commit of what is there; `Commit` in the name of the request's
  person (an `AsyncLocal` set by a middleware after authentication in `ConsoleHost`) or `the console`; a failed commit is logged.
- Commits made by: `ConsoleConnections.Save`/`Delete`, `ConsoleBindings` (its write), `AgentsController` (policy save, definition save,
  build helper install). `ConsoleAgents.cs` is not touched (another worker's file); its own writes outside these routes are not committed.
- `ConfigHistoryController` (`/api/config/history`, `commits/{sha}`, `uncommitted`, `uncommitted/commit`, `commits/{sha}/revert`), admin only.
- `DbDataKit/README.md`, "Configuration history".
- Test: `ConsoleConfigRepositoryTests` (author, console's own change, hand edit uncommitted, revert, removal).

## Left

- Release notes written. The "Done when" test through the API (change a connection by `PUT /api/outside-connections/{name}` and see the commit's author) and through
  the automatic change; a screen (history, uncommitted files, undo) and its `docs/ui-editors.md` row; release notes entry.
- Check that staging a folder path (`agents/<name>`, `skills/`) with LibGit2Sharp's `Commands.Stage` works, and that a never-tracked missing path
  does not throw.
- Check the existing console suites: the directory is now a git repository with a `.gitignore`; a test that lists the directory may see them.
- `scripts/check_caught_exceptions.py` on the `catch (Exception)` around `Committed` handlers (copied from the existing pattern).

## Open questions and defaults

- Default: "the automatic removal" of the row. The console's clean-up after a connection file was deleted by hand removes MCP clients, which are
  state rows, not files; nothing is committed then, and the hand deletion stays uncommitted. Example: an operator deletes
  `connections/outside-agents.yml` on the machine; the next call of a client through it removes the client; the history shows nothing until an
  administrator commits the deletion. Option: the console commits the deletion as `the console` when it acts on it.
- Default: a commit's author address is `<person id>@dbdatakit.console`, so two people of one name are told apart.
- Default: undo is refused while hand edits are uncommitted.
- Default: what is kept is the five paths above; the knowledge projects (`knowledge/`, `install-knowledge/`) are left out as they may be git
  repositories of their own.

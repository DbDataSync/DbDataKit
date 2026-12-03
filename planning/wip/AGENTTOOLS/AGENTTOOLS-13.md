# AGENTTOOLS-13: remove `ui mcp` (draft)

Drafted on `backup/draft-agents`, after AGENTTOOLS-6 and -10. Compile-only checks plus a few test classes; the branch is not ready.

## Built

- Shared command line (`Shared/src/DbDataKit.Cli`): the stdio server (`McpServer`), `UiNoun`, `McpGate`, `ApprovalRequest`, the audit types
  (`IMcpAudit`, `McpAuditLog`, `TextWriterAudit`, `McpAuditEntry`) and `ConsoleReporting.cs` (`ConsoleReporter`, `CompositeAudit`) are deleted.
  What the agent runtime still needs stays: `OfferedCommands` (`Offered`, `ToolName`, `Describe`, `RunToolAsync`), `McpOptions` without `Gate`
  (and without `ui` in `Always`), and `Prompting`, `ApprovalDecision` and `TraitPrompting.Default` (was `McpGate.Default`) in `Prompting.cs`.
- Sync and the Gateway: the `ui` noun and `NotForAgents` are gone; `schemas/mcp-tools.json` of both and the tests that checked them are deleted;
  `schemas/output.schema.json` of both lost the `ui mcp` entries (the Gateway's regenerated, Sync's edited by hand: it could not be built here).
- Build: `ui mcp`, `Mcp/McpCommand.cs`, `Mcp/McpServer.cs`, `Mcp/Prompts.cs`, `Mcp/Resources.cs`, `project agent-kit --mcp` (`McpConfig`) and the
  agent kit's section "If the dbdatabuild tools are available" are deleted; `docs/commands.md` regenerated; `schemas/output.schema.json` lost the
  agent kit's `mcp` member. `Mcp/ToolSurface.cs` stays (the web page uses it).
- Console: `/api/agents/outside/ask`, `/outside/ask/{id}`, `/outside/events`, `ConsoleAgents.AskForOutside` and `AgentTokenCredentials` (the Basic
  sign-in, the AGENTTOOLS-4 adapter) are deleted. `McpClientCredentials` moved to its own file and holds `Allows` (now `/mcp` and
  `/api/agents/whoami` only). `ConsoleAgents.Answer` still answers an `mcp`-origin step of the MCP endpoint.
- Files touched in the other worker's area, kept minimal: `AgentsController.cs` (the outside routes and their records removed, class comment);
  `McpClientsTests.cs` line 99 (the outside route it probed now answers 403 at the gate; it probes `/api/agents/audit` instead);
  `Shared/web/console/src/agents.ts`, `agents.test.ts` and `pages/AgentsPage.tsx` ("Connect an outside agent" shows the endpoint and the bearer
  header instead of the `ui mcp --report-to` command; `connectCommand` became `connectLines`; the inbox hint).
- Goldens: the Gateway's and the Workspace's `mcp-tools.txt` list operations only; their tests that added a fake verb to the golden, and the
  Gateway's "refusing data leaves out the semantic verbs" test, are deleted (they were about commands in the golden).
- Tests saying `ui mcp` is an unknown command as any other: `CliGrammarTests.Ui_mcp_is_an_unknown_command_as_any_other` (Gateway),
  `CliTests.Ui_mcp_is_an_unknown_command_as_any_other` (Build). Console: `An_agents_token_is_no_password_and_the_console_takes_no_outside_agents_record`
  replaces the two outside-agent tests.
- Docs: `docs/agent-tools.md` (the sections "Model Context Protocol: `ui mcp`", "Approvals through MCP", "Recording and asking in the console", the
  outside routes bullet and the old-token bullet; the goldens paragraph now says the Gateway's and Workspace's files list operations),
  `docs/semantic/architecture.md`, `DbDataBuild/docs/agents.md`, `DbDataBuild/docs/interfaces.md` (the MCP server and MCP app sections),
  `DbDataBuild/README.md`, `DbDataBuild/docs/concepts.md`; a release note "`ui mcp` is removed".
- Deleted tests: `Shared/tests/DbDataKit.Cli.Tests/McpServerTests.cs`, `McpApprovalTests.cs`, `McpReportTests.cs`,
  `DbDataBuild/tests/DbDataBuild.Tests.Unit/McpServerTests.cs`, Sync's and the Gateway's `TheCheckedInMcpToolListIsCurrent`.

## Left

- **Build's web page has no command that starts it** (see the question below). Until it is answered these still name `ui mcp`:
  `DbDataBuild/tests/DbDataBuild.Web.Tests` (fixtures.ts, playwright.config.ts, apply.spec.ts: the Playwright job in `dbdatabuild-ci.yml` fails),
  `DbDataBuild/packaging/mcpb/manifest.json`, `DbDataBuild/scripts/pack-mcpb.sh`, `mcp-app-host.mjs`, `mcp-advertise-ui.mjs`,
  `Web/WebActions.cs` (a refusal says "Start `dbdatabuild ui mcp --allow-apply`"), `Web/index.html`, `DbDataBuild/DESIGN.md` section 9.7,
  `DbDataBuild/docs/review.md`, `docs/progress/OPEN-ITEMS.md`, `docs/keys.md`, `docs/ci-lessons.md` row "the page of a Build server cannot be opened
  by `goto`" (a shared file: an entry is added, never rewritten) and `docs/ci-and-testing.md` line 30. `scripts/check_docs_commands.py` fails on four
  of them (DESIGN.md twice, ci-lessons.md, ci-and-testing.md).
- `scripts/dev-mcp-tools.json` holds the checksums of the goldens: the Gateway's and the Workspace's changed here (and the console's and the
  Gateway's in AGENTTOOLS-6 and -10), so `check_dev_mcp_tools.py` fails until it is written again from a running development instance
  (`scripts/dev-instance.sh start`, then `python3 -I scripts/dev-mcp.py --write-tools`).
- `docs/architecture.md` line 158 ("**Planned.** `ui mcp` is removed from every program.") moves to the description of what is built when the task
  lands; the file changes only with the owner's approval.
- The comments of the `agents` module's migration (`AgentsModule.cs`: the `conversation` origin "mcp (an outside agent through ui mcp)" and the
  `agent_token` table "gives to `ui mcp --report-to`") are left: a migration's text is not edited in place (`check_state_migrations.py`).
- Sync's test project compiled only with `-p:CopyLocalLockFileAssemblies=false` (the machine ran out of disk); no Sync test was run, and Sync has
  no test yet that `ui mcp` is an unknown command.
- "Done when" not yet checked by a CI run: every product's suite, the console's Playwright suite, `check_dev_mcp_tools`, `check_docs_commands`.
- `planning/CLI.md` lines 136, 168, 198 name `ui mcp` as AGENTTOOLS-13's; they go when the task leaves the subject.

## Question for the owner

**How is Build's web page served once `ui mcp` is gone?** The page (`Web/WebServer.cs`, the plans screen, the apply panel) was reached only through
`ui mcp`'s `show` tool or as an MCP app; its Playwright suite starts `dbdatabuild ui mcp` to get a one-time link, and the `.mcpb` package for
Claude Desktop starts `ui mcp`. Example: Ana runs `dbdatabuild ui mcp --project .` in Claude Desktop and asks to see the plan: today a link opens the
page; after this draft, `ui mcp` is an unknown command and nothing opens the page.

1. Remove the page as well: `Web/`, the Playwright suite and its CI job, the `.mcpb` package and its scripts; a person reads and applies plans in the
   Workspace's build project and on the Runner. Less to keep; the terminal (`ui terminal`) stays for a person on the machine.
2. Keep the page behind a command of its own (`dbdatabuild ui web --project .`, a one-time link printed on the terminal), with no MCP; the Playwright
   suite starts that. The `.mcpb` package goes.
3. Keep Build's `ui mcp` until the Workspace's build project covers the page (plans, apply), and remove it then as a task of its own.

Recommendation: option 1, if the Workspace's build project already shows plans; option 2 otherwise.

## Defaults taken

1. **The command goldens of the Runner stay commands.** The Runner has no operations yet (AGENTTOOLS-9), so its `mcp-tools.txt` still lists its
   verbs; the Gateway's and the Workspace's list operations only. Example: adding a verb `runs prune` to the Runner adds a line to its golden; adding
   a verb `views prune` to the Gateway adds none.
2. **`OfferedCommands` keeps the rule of which commands are an agent's**, used by `CommandTools.From` (tests), `AgentCatalog.Of` and
   `CommandSurface.Golden`; `McpOptions` keeps its name. Example: an agent package's command tools still leave out `server run` and every changing
   verb unless writes are allowed.
3. **A token signs in only as a bearer token, on `/mcp` and `/api/agents/whoami`.** A personal access token of the identity home sent as Basic
   credentials is held to the same two paths (as it was, less the outside routes). Example: `curl -u ana:<token> https://console/api/agents/whoami`
   now gets 401 with an agent's token.
4. **"Connect an outside agent" stays on the Agents page**, showing `https://<console>/mcp` and `Authorization: Bearer <token>`, until the MCP
   clients tab (AGENTTOOLS-11) replaces it. Example: Tess makes a token named `claude-desktop`, copies the two lines into Claude Desktop's
   configuration, and her agent's calls appear in the record.
5. **A token made before MCP clients existed signs in nowhere** (it was kept only for the Basic sign-in). Example: Bob's old token gets 401 at
   `/api/agents/whoami`; he makes a new one.
6. **Build's agent kit loses its MCP section and `agent-kit --mcp`** rather than pointing at the console's endpoint. Example: `dbdatabuild project
   agent-kit --write --mcp` is refused as an unknown option.

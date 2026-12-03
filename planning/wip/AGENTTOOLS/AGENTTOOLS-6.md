# AGENTTOOLS-6: the console's embedded agent on operations as the person (draft)

Drafted on `backup/draft-agents` by a drafting worker: compiled, a few test classes run. Not ready.

## Built

- `IAgentOperations` (in `DbDataKit/src/DbDataKit.Server/ConsoleAgents.cs`) replaces `IAgentToolSource` and `ConsoleToolSource`
  (removed): `ConsoleAgentOperations` gives what `ConsoleMcp.OfferedAsync` offers (the console's operations, then each paired server's,
  relayed), `Known()` (the same without asking a server: `ConsoleServerOperations.Known()`, from the lists kept), `CallerOn` and a pipeline
  built from the registered `OperationPipelineOptions` with the prompting given. `NoAgentOperations` for the console's command line.
- `ConsoleAgents.StartAsync`: the tools are `OperationTools.From(...)` over the operations the definition names, with a caller made per call
  (the person as they are then, `OperationConnection.EmbeddedAgent`, `Via` = the model provider that answered the turn, else the slot's first;
  then `CallerOn` for a server's operation), the console's pipeline with `OperationPrompting.From(policy, agent settings)` read per call, an
  `OperationSession` per conversation, and the conversation's desk as approver (`OperationTools.Approver`, which records ask and answer in
  the conversation's record). `ConsoleAgents.OfferedToolsAsync` gives the tool names a definition may name.
- `agent check` and the screens' reports (`Catalog`, `ToolsFor`) read `Known()`; `OperationTools.Described` gives tools that only describe.
- Shared: `AgentTool.AsksItself` (the gate lets such a tool through, so a step is asked about once, by the pipeline); `OperationTools`
  gains the overload with `Func<Operation, OperationCaller>`, `Described` and `Approver`; an operation that asks every time is described with
  `DeclaredPrompting = Ask`; `AgentSession.AnsweredBy` (the model that answered the last turn, from the fallback client's holder).
- `ConsoleHost`: `OperationPipelineOptions` registered as a singleton and the pipeline built from it; `IAgentOperations` registered.
- `AgentsController` (touched minimally): starting a conversation, sending a message and cancelling need `Policies.Viewer` (were Admin);
  the class comment says so. No other change in that file.
- Golden: `DbDataKit/tests/DbDataKit.Server.Tests/golden/mcp-tools.txt` lists only operations (the seven command lines removed);
  `ConsoleCommandSurfaceTests` compares operations only.
- Tests: `DemoAgentOperations` (a test operation `thing show`, no needs, beside the console's) replaces `DemoTools` in
  `ConsoleAgentsTests`, `ConsoleEvaluationTests`, `ConsoleModelsTests`; the scripted model stands for the provider `local`
  (`connections/local.yml`, ollama) so the agent data rules can read its location. New in `ConsoleAgentsTests`:
  `The_chat_offers_the_tools_the_consoles_mcp_endpoint_offers_the_same_person` (tools/list on `/mcp` with a client token against
  `OfferedToolsAsync`) and `A_viewers_agent_cannot_change_anything_and_is_told_the_role_it_needs` (`user update`, `invite create`).
  The test that a viewer cannot start a conversation became `A_message_to_someone_elses_conversation_is_refused`.
- Docs: `docs/agent-tools.md` ("Talk to an agent", the golden paragraph, the data rules' last paragraph) and an entry in
  `docs/release-notes-pending.md`.

Run: `ConsoleAgentsTests`, `ConsoleCommandSurfaceTests`, `ConsoleEvaluationTests`, `ConsoleModelsTests`: 31 passed.

## Left

- `scripts/dev-mcp-tools.json` holds the checksums of the goldens, so `check_dev_mcp_tools.py` fails until it is written again from a running
  development instance (`scripts/dev-instance.sh start`, then `python3 -I scripts/dev-mcp.py --write-tools`).
- The "Done when" tests are written and pass locally; CI's full run of `DbDataKit.Server.Tests` not run (other classes may construct
  `ConsoleAgents` or name `IAgentToolSource`; none found by grep).
- `planning/AGENTTOOLS.md`, "What exists today": the bullets on the console's embedded agent and on the command surface still describe
  the console-authority tools; rewrite when the task is resolved. AGENTTOOLS-12 (docs) depends on this task.
- The Agents page (web): it may still say only an administrator talks to an agent, and may hide the chat from a viewer; not checked.
- `ConsoleAgents.cs` class comments elsewhere (`IBuildRelay` build-helper path) unchanged: AGENTTOOLS-8.

## Defaults taken (each to become a proposal `AGENTTOOLS-P<n>` when resolved)

1. **The console's read-only commands are no longer an agent's tools.** `bundle show`, `knowledge check|orphans|context`, `service
   status|check|unit` were the built-in agent's tools with the console's authority; they are not operations, so they are gone from the chat.
   Example: an agent whose `agent.yml` has `- command: knowledge check` gets `DBD-AGT-020 The command 'knowledge check' does not exist` and
   does not start. Options: (a) as built; (b) write the knowledge verbs as console operations (needing `viewer`) so such definitions keep
   working as the person. The row says "existing agent definitions keep working with the person's reach"; read here as "the format is
   unchanged and the tools run as the person". Recommendation: (b) for the three knowledge verbs, (a) for `bundle` and `service`.
2. **An evaluation run acts as nobody.** `ConsoleEvaluation` starts conversations as the person `evaluation`, who is no user, so every
   operation with a need is refused by role. Example: an evaluation case that expects `tools-called: user_list` fails with "'user list' needs
   the role 'admin'". Options: (a) as built; (b) the person who started the run (none for an automatic run); (c) fixtures of the case answer
   the tools. Recommendation: (c).
3. **Any signed-in person may talk to an agent** (the Admin policy on start, send and cancel became Viewer), since the agent now reaches only
   what the person may. Example: Vic, a viewer, starts a chat with `helper` and its `user update` is refused by role.
4. **The data rules match the provider that answered the turn.** Before any turn has answered, and for a slot bound to one model, the slot's
   first provider. Example: the slot lists `local` then `cloud`; `local` fails and `cloud` answers the turn that asks for
   `semantic_model_query_on_edge_gateway`; the call is matched as `model-provider: cloud`, so `match: { model-location: cloud }` holds.
5. **`agent check` knows a server's operations only once the console has listed them since it started** (`Known()`). Example: right after a
   restart, Ana opens the definition that names `file write on workspace` and sees DBD-AGT-020 until a conversation or an MCP client lists the
   tools. Recommendation: list each server's operations at start, or let `Known()` ask once.
6. **The console's command line counts no operation tools** in `knowledge check`'s agent budgets (`NoAgentOperations`), so its budget of an
   agent's fixed part is smaller than the running console's.
7. **A relayed call from the chat names no client to the server** (AGENTTOOLS-P57 as built): the Workspace records Ana's own call.

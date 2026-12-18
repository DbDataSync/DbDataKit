# CONFIG-4c: the Runner's bindings in its part of the central configuration

Started from backup/config-4b (PR #671).

## Design being built

- A server's bindings are `bindings.yaml` of its part (`definition-bindings/1`, `DefinitionBindingsFile` in DbDataKit.Web): by kind, definition and
  channel, the `slots`, a `revision` (the token a caller passes), `bound_by`/`bound_at`, `production_confirmed` (by slot: who, when, note) and
  `run_without_sandbox` (by version: who, when, note).
- `DefinitionPublisher` reads and writes bindings through `IDefinitionBindings`; `DefinitionBindingStores.Use(state, file)` names the file once per
  server; a state nobody named keeps them in memory (tests, command lines). The definitions module drops `definition_binding` (migration 8).
- The confirmation of a production connection in a non-production channel is a field of that channel's binding; the Runner refuses a bind without
  it (409) and refuses a run without it, reading its copy.
- Running without the sandbox is allowed per channel and per version: allowing version 4 in `test` does not allow it in `prod`, and version 5 waits
  for its own allowance in each channel.

## Built so far

- State: `IDefinitionBindings`, `ChannelBindings`, `BindingGrant`, `BindingChange`, `MemoryDefinitionBindings`, `DefinitionBindingStores`;
  `DefinitionPublisher` over the store; migration 8 drops `definition_binding`.
- Web: `DefinitionBindingsFile`.
- Runner: `bindings.yaml` is a root of the copy and checked with it; the server, the command line and the harness name it
  (`RunnerConfigCopyApi.UseBindings`); bind and unbind write it; the confirmation of a production connection is a field of the channel's binding
  (bind-time 409 and run-time refusal read it); running without the sandbox is per channel and version (`PUT /api/v1/run-without-sandbox`,
  `posture-choices` refuses `unsandboxed` naming it); `package allow-production-binding` writes the file; the Packages screen allows per channel.
- Gateway: `gateway/bindings.yaml` named at the state's opening; checked with the part.
- Tests passing: State.Tests 1214, State.Api.Tests 74, Runner.Tests 284, Runner.Execution.Tests (Sandboxed, ConnectionSlot), Agents.Tests 250,
  runner web vitest 157.

## Left

1. Runner: `RunnerConfigCopyApi` roots and check take `bindings.yaml`; `RunnerServer` names the file; `RunnerPublishing` bind/unbind/confirm on the
   file (no `PostureGuard` for bindings); `RunnerSlotResolver` reads confirmations from the file; `AuthorCodePolicy.Allowance(package, channel,
   version)`; the run-without-sandbox route and the Packages screen's allow button with a channel; `posture-choices` refuses `unsandboxed` naming the
   new route; CLI `package allow-production-binding` writes the file.
2. `runner.posture_choice` goes: the five settings no code enforces (run_in_process, longer_limits, privileged_account, recompile_on_instance,
   per_package_account) need a decision (proposal) or a home.
3. Gateway: `GatewayHost` names `gateway/bindings.yaml` for its agents' bindings.
4. Console: `bindings.posture_choice` goes: a delivery channel's confirmation becomes a field of its entry in `bindings.yml`; the combined list reads
   the files; MCP tools `posture_*_on_runner`.
5. Docs: `docs/channel-bindings.md` rewrite, Runner README, configuration.md, formats.json `definition-bindings`, ui-editors, release notes,
   TRUSTZONES-17 part 1 and AGENTTOOLS-9 references.
6. Tests: the required one (a production connection bound to a non-production channel without its confirmation is refused by the Runner from its
   copy), and "no setting the rule calls configuration is read from a state table".

## Choices

- The file is written whole on each change (comments are not kept), every text quoted.

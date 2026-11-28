# AGENTTOOLS-1: work in progress

## Built so far

- `Shared/src/DbDataKit.Operations`: `Operation<TInput, TOutput>` (noun and verb, summary, effect class, traits, role by name, rule kinds,
  input and output schemas made from the types, closed), `OperationCaller`, `OperationPipeline` (role by name, input, approval for an agent's
  step, handler), `OperationCatalog`, `OperationSurface` (audit, golden, role checks read from the handler's code), the command-line adapter
  (`OperationVerbs`) and the MCP adapter (`OperationMcp`).
- The web adapter (`OperationEndpoints` in `DbDataKit.Web`) and the agent-tool adapter (`OperationTools` in `DbDataKit.Agents`).
- `Shared/tests/DbDataKit.Operations.Tests`: 36 tests, the four adapters among them.

## Not built yet

- README of the library; the line in the Cli README.

## Open questions

(none yet)

## Defaults taken

(none yet)

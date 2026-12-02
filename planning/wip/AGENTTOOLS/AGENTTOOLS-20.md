# AGENTTOOLS-20: a server's operations on the console's `/mcp` (work in progress)

## Built so far

- `MapServerOperations` (DbDataKit.Web), `OperationDescriptions`, `RelayedOperation`, `Operation.Server`, `OperationMcp.CallerFor` (DbDataKit.Operations).
- Console: `ConsoleRelay.OperationsOfAsync` / `CallOperationAsync`, `ConsoleServerOperations`, `ConsoleMcp` offers and runs them.
- Tests: `RelayedOperationTests` (Shared), `ConsoleServerOperationsTests` (console). Docs: agent-tools.md, the Operations README.
- Planning: row removed; AGENTTOOLS-8, -9, -10 point at `MapServerOperations`; the defaults are AGENTTOOLS-P33 to P36.

Left: the before-you-push list, the merge of `next` once AGENTTOOLS-17 lands (its new data-rule form changes the policy file of the new test).

## Open questions

## Defaults taken

All four written as AGENTTOOLS-P33 to P36.

# AGENTTOOLS-18 (work in progress)

Built:
- `OperationPipeline.InvokeAsync` refuses an agent's call whose `Via` is empty or blank first, before the role, as the new kind
  `OperationErrorKinds.Caller` ("caller"): `'note list' is refused: this agent's call does not name its model provider or MCP client. Nothing ran.`
- `AgentDataRuleStage` no longer holds a call without `Via` to every provider rule; the "a model provider, which holds for an agent that does not
  name its model provider" wording is gone.
- Tests: the old `AgentDataRulesTests` test is replaced by the new behaviour; `OperationTests` gives its MCP caller a client.
- `Shared/src/DbDataKit.Operations/README.md`: the order of the checks, the `caller` kind, the stop of a rule stage, the web endpoint's 403.

Not built: nothing of the row is left.

Defaults taken:
- The check comes first, before the role check, and its refusal kind is a new `caller` (403 on the web, exit 1 on the command line), recorded in
  the audit as refused. A person sees it only if a host is broken.

Open questions: none.

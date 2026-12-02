# AGENTTOOLS-16 (work in progress)

Built:
- `AgentDataRules.Problem` and `AgentDataRules.From(AgentPolicyResult?, ...)`: a policy file that does not read gives no rules and a problem
  naming the file and its first error; the console builds the rules from `ConsoleAgents.ReadPolicy()` on every call.
- `AgentDataRuleStage` stops every agent's call (`OperationRuleDecision.Stop`, a refusal with a reason in place of a rule) while the policy does not
  read, and when a built-in agent's model provider is not among the install's providers that read, before it looks at the traits.
- `ConsoleAgents.RefuseUnreadablePolicy`, called by `ConsoleHost.Build`: the console does not start while the file has an error.
- Tests: `AgentDataRulesTests` (two new), `ConsoleMcpTests` (three new; the existing pipeline test writes its provider file).
- `docs/agent-tools.md` examples carry the real sentences; two release-note entries.

Not built: nothing of the row is left.

Defaults taken:
- The location check stops the built-in agent only (`OperationConnection.EmbeddedAgent`, its `Via`). An outside agent has no connection until
  AGENTTOOLS-19 lands; with it, the check moves to the caller's model connection (merge).
- The "conversation" of the row's test is the console's pipeline called with a built-in agent's caller: the built-in agent still calls commands,
  not operations, until AGENTTOOLS-6.
- The built-in agent's own conversations (commands, prompting minimums, limits, the cloud fall-through of `ConsoleModels`) still read a policy that
  does not read as no policy: outside this row, which is about operations. To be a proposal.

Open questions: none.

# AGENTTOOLS-16 (work in progress)

Built so far: nothing yet.

Plan:
- `AgentDataRules` carries why the rules cannot be read (the policy file and its first error); the console builds it from the policy's
  diagnostics on every call.
- `AgentDataRuleStage` stops every agent's call while the policy does not read, and every agent's call whose model provider's
  location is not in the install's list, before it looks at the traits.
- The console refuses to start while `agent-policy.yml` has an error.

Open questions: none yet.

Defaults: none yet.

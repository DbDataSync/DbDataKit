# AGENTTOOLS-7 (work in progress)

Built so far:
- `OperationFailedException.Details` (open JSON beside the sentence) through every adapter, and `OperationFailures.Upstream` (502 on the web).
- The one approval of a DDL `task run`: the Runner's operation takes `statements` and `version` and checks the console's signed approval; the
  console signs when the call carries statements (`DdlApproval`), an agent's such call asks every time (`DdlApproval.Stage`), and the screen's route
  `api/runner-runs/...` runs the relayed operation. The Runner's run route refuses every DDL run.

Not built:
- The deploys as operations: their outputs pass the answers of other servers through, and an operation's output schema must be closed. To become
  proposal AGENTTOOLS-P1.

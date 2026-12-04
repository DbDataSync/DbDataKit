# AGENTTOOLS-25: a refused call's audit entry names its target

Built: `OperationPipeline.InvokeAsync` reads the first target input the call gives before any check and keeps only that value; the
entry of a refused call (caller, role, input, rule, approval) names it. Pipeline test, the users', servers' and identity home's
refusal tests updated; `DbDataKit.Operations` README and `DbDataKit/README.md` say so.

Not yet: test runs of the console's suite.

Open questions: none. Defaults: none.

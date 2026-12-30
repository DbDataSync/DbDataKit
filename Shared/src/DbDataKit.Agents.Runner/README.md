# DbDataKit.Agents.Runner

The agent runtime in a Runner task's process. A package that depends on an agent (`depends_on: [agent:triage]` in its
publish) is given that agent's version active in the run's channel, with the skills and subagents it names, and the
model its slot is bound to there. The Runner holds the model and its key; the task sends each turn and gets the answer.

```csharp
var agent = await RunnerAgent.LoadAsync(Agents, "triage", ct);
var answer = await agent.RunAsync($"Classify this ticket: {ticket.Text}", [lookupOrder], ct);
if (answer.Completed) Run.Log.LogInformation("triage: {Answer}", answer.Text);
```

- `RunnerAgent` reads the agent from the definitions the run was given and runs one conversation per `RunAsync`. The
  agent is offered the tools the job gives that its definition names; a tool it names that the job does not give answers
  that it is not there. Nothing asks for an approval and nothing is remembered between runs.
- `HostedChatClient` is the agent's model as `IChatClient`: one model handle of the run, one recorded conversation.
- `RunnerEvaluation` runs the agent's evaluation set the same way and keeps the result with the Runner. The Runner's
  built-in package `dbdatakit-agents` runs it; a promotion of the agent reads its score.

How it works: [docs/agent-tools.md](../../../docs/agent-tools.md), "Unattended agents on a Runner".

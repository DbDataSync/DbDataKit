namespace DbDataKit.Runner;

/// <summary>
/// The names of the Runner's built-in package <c>dbdatakit-agents</c>: its task <c>evaluate</c> runs the evaluation set of the agent its input <c>agent</c> names, on the model that agent's slot is bound to in the run's channel, and the
/// Runner keeps the result; a promotion of the agent's version reads its score. The engine, the management API, the protocol and the package's own job share these names.
/// Design: docs/agent-tools.md#evaluation-on-a-runner
/// </summary>
public static class AgentsPackage
{
    /// <summary>The package's name on every runner.</summary>
    public const string Name = "dbdatakit-agents";

    /// <summary>The package's assembly, which the task host loads.</summary>
    public const string Assembly = "DbDataKit.Runner.Agents.dll";

    /// <summary>The task that runs an agent's evaluation set.</summary>
    public const string Evaluate = "evaluate";

    /// <summary>The input naming the agent: a run of the package is given that agent, as the run's channel serves it, with the skills and subagents it names.</summary>
    public const string AgentInput = "agent";
}

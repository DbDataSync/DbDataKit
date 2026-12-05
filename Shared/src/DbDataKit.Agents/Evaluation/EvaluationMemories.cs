namespace DbDataKit.Agents.Evaluation;

/// <summary>
/// The memories of one run of one case. They start empty, the agent's memory tools remember and forget in them as the person <see cref="Person"/>, and they are dropped with this object when the run ends,
/// so nothing an earlier run wrote is given to a later one and nothing reaches the host's memory store. The tools ask nobody: what they write lives only as long as the run, and an evaluation has nobody to ask.
/// Design: docs/agent-tools.md#evaluation-sets
/// </summary>
public sealed class EvaluationMemories(TimeProvider? time = null)
{
    /// <summary>The person an evaluation's conversation runs as.</summary>
    public const string Person = "evaluation";

    /// <summary>The run's memories: give it to the context assembly the way a conversation is given the host's.</summary>
    public MemoryService Service { get; } = new(new InMemoryMemoryStore(), time);

    /// <summary><c>memory_remember</c> and <c>memory_forget</c> over the run's memories (none when both kinds are off), as <see cref="MemoryService.Tools"/> makes them, except that they never ask a person.</summary>
    public IReadOnlyList<AgentTool> Tools(AgentRunContext context, MemorySwitches switches, string? workRef) =>
    [
        .. Service.Tools(context, switches, workRef).Select(t => new AgentTool(t.Name, t.Description, t.Traits, t.InputSchema, t.Source, t.InvokeAsync)
        {
            AsksItself = true,
            DeclaredPrompting = t.DeclaredPrompting,
            Precheck = t.Precheck,
            ResultKind = t.ResultKind,
        }),
    ];
}

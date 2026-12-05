namespace DbDataKit.Agents.Evaluation;

/// <summary>
/// The tools of one case of an evaluation, answered from the case's fixtures: a call of a tool the case gives a fixture for returns the fixture, and nothing runs; a call of a tool it gives none for is
/// an error the model reads, and the case fails with <see cref="Problem"/>. So a case gives the same result whoever runs it, and an evaluation changes nothing on the host.
/// The arguments are not compared: a tool returns its one fixture whatever it is given. Design: docs/agent-tools.md#evaluation-sets
/// </summary>
public sealed class EvaluationFixtures(EvaluationCase evaluation)
{
    private readonly Dictionary<string, string> _fixtures = evaluation.Fixtures.ToDictionary(f => f.Key, f => f.Value, StringComparer.Ordinal);
    private readonly List<string> _missing = [];

    /// <summary>The tools the agent called that the case gives no fixture for, in the order first called.</summary>
    public IReadOnlyList<string> Missing { get { lock (_missing) return [.. _missing]; } }

    /// <summary>Why the case fails because a tool had no fixture; null when every tool called had one.</summary>
    public string? Problem => Missing is { Count: > 0 } missing
        ? $"The agent called {string.Join(", ", missing)}, and the case gives no fixture for {(missing.Count == 1 ? "it" : "them")}: add each under `fixtures` with what it returns."
        : null;

    /// <summary>The tool as the case answers it: its name, description, traits and schema as they are, its call answered from the fixture. It never asks a person, since nothing runs.</summary>
    public AgentTool Answer(AgentTool tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        return new AgentTool(tool.Name, tool.Description, tool.Traits, tool.InputSchema, $"fixture of {evaluation.Name}", (_, _) =>
        {
            if (_fixtures.TryGetValue(tool.Name, out var fixture)) return Task.FromResult(new ToolOutcome(fixture, false));
            lock (_missing) if (!_missing.Contains(tool.Name, StringComparer.Ordinal)) _missing.Add(tool.Name);
            return Task.FromResult(new ToolOutcome($"The evaluation case '{evaluation.Name}' gives no fixture for {tool.Name}, so the call was not answered.", true));
        })
        {
            AsksItself = true,
            DeclaredPrompting = tool.DeclaredPrompting,
            ResultKind = tool.ResultKind,
        };
    }
}

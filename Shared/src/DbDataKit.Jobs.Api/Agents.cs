namespace DbDataKit.Jobs.Api;

/// <summary>
/// The agents a run was given: the agent definitions its package depends on, with the skills and subagents those depend on, at the versions active in the run's channel when the run started, and the model each agent is bound to there.
/// A run reads only these definitions and opens the model of only these agents. The model is a connection the Runner holds: the task sends the conversation and gets the answer, and never receives the model's address or key.
/// The agent runtime (<c>DbDataKit.Agents.Runner</c>) is the usual caller; a job rarely calls this itself.
/// </summary>
public interface IRunAgents
{
    /// <summary>The definitions the run was given, <c>kind:name</c> (<c>agent:triage</c>, <c>skill:lookup-order</c>) to the version.</summary>
    IReadOnlyDictionary<string, int> Given { get; }

    /// <summary>A definition the run was given, with its files. A definition it was not given is refused with a <see cref="RunDefinitionException"/> naming it.</summary>
    Task<RunDefinition> ReadAsync(string kind, string name, CancellationToken ct = default);

    /// <summary>Opens the model the agent <paramref name="agent"/> is bound to in the run's channel. Each request on it is a turn of one conversation, which the Runner records.</summary>
    Task<IModelConnection> OpenModelAsync(string agent, CancellationToken ct = default);

    /// <summary>Keeps the result of an agent's evaluation set (the JSON of the evaluation's result) with the Runner. Only a run of the Runner's built-in package <c>dbdatakit-agents</c> may.</summary>
    Task<string> RecordEvaluationAsync(string resultJson, CancellationToken ct = default);
}

/// <summary>A definition a run was given: its kind, name and version, its manifest (an agent's <c>agent.yml</c>, a skill's <c>SKILL.md</c>), its files by path, and what it depends on (<c>kind:name</c>).</summary>
public sealed record RunDefinition(string Kind, string Name, int Version, string Manifest, IReadOnlyList<RunDefinitionFile> Files, IReadOnlyList<string> DependsOn);

/// <summary>A file of a definition's version: its path inside the version (<c>/</c> between the parts) and its bytes.</summary>
public sealed record RunDefinitionFile(string Path, byte[] Content);

/// <summary>A definition the run asked for that it was not given, or that the Runner could not read.</summary>
public sealed class RunDefinitionException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The model of an agent, held by the Runner (the connection API <c>model/1</c>): one conversation, each request a turn. The request and the answer are JSON in the form the agent runtime writes
/// (<c>ModelExchange</c> of <c>DbDataKit.Agents</c>): the messages, the tools offered and the options; the answer, its usage and the model that answered.
/// </summary>
public interface IModelConnection : IAsyncDisposable
{
    /// <summary>The agent whose model this is.</summary>
    string Agent { get; }

    /// <summary>One turn: sends <paramref name="requestJson"/> and answers the model's response. <paramref name="contextRecord"/> is what the turn was given (<c>layer/id@version</c> per line), kept with the turn's record.</summary>
    Task<ModelAnswer> ChatAsync(string requestJson, string? contextRecord, CancellationToken ct = default);
}

/// <summary>The model's answer to one turn: the response as JSON, the model that answered (<c>connection/model</c>), the turn's number in the conversation, from 1, and its price as the model's connection lists it (0 when it lists none).</summary>
public sealed record ModelAnswer(string ResponseJson, string Model, int Turn, decimal Cost = 0m);

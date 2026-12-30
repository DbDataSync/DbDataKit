using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Agents.Evaluation;
using DbDataKit.Agents.Projects;
using DbDataKit.Cli;
using DbDataKit.Config.Yaml;
using DbDataKit.Jobs.Api;
using DbDataKit.Knowledge;
using Microsoft.Extensions.AI;

namespace DbDataKit.Agents.Runner;

/// <summary>What an agent did with one task: its answer, how it stopped and why, what it used, the tool calls it made and the model that answered last.</summary>
public sealed record RunnerAgentAnswer(string Text, AgentStop Stop, string? StopMessage, RunUsage Usage, decimal Cost, IReadOnlyList<RecordedToolCall> Calls, string? Model)
{
    public bool Completed => Stop == AgentStop.Completed;
}

/// <summary>
/// An agent in a Runner task: the agent a package depends on, read from the definitions the run was given (its <c>agent.yml</c>, instructions and knowledge, the skills and subagents it names), run on the model the Runner holds for
/// it. The job gives the tools: the agent is offered the ones its definition names, and a tool it names that the job does not give answers that it is not there. No person is in the run, so nothing asks for an approval and nothing is
/// remembered between runs; each run of <see cref="RunAsync"/> is one conversation, which the Runner records turn by turn with what each turn was given.
/// Design: docs/agent-tools.md#unattended-agents-on-a-runner
/// </summary>
public sealed class RunnerAgent
{
    /// <summary>The folder of an agent version's files that holds the files of the project it was published from (its shared knowledge, <c>project/knowledge/...</c>).</summary>
    public const string ProjectFolder = "project";

    private readonly IRunAgents _agents;
    private readonly IReadOnlyDictionary<string, int> _versions;

    private readonly IReadOnlyDictionary<string, string> _files;

    private RunnerAgent(IRunAgents agents, string name, IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, int> versions)
    {
        _agents = agents;
        _files = files;
        var project = AgentProject.Read(files);
        Name = name;
        Project = project;
        _versions = versions;
        Definition = project.Agent(name)?.Definition ?? throw new InvalidOperationException($"The agent '{name}' does not read: {Problems(project)}");
    }

    public string Name { get; }

    /// <summary>The version of the agent the run was given.</summary>
    public int Version => _versions[$"{AgentDefinitions.Agent}:{Name}"];

    public AgentDefinition Definition { get; }

    /// <summary>The agent, its skills and its subagents laid out as an agent project, as the Workspace keeps one.</summary>
    public AgentProject Project { get; }

    /// <summary>
    /// Reads the agent <paramref name="name"/> from the definitions the run was given, with the skills and subagents it depends on. A definition the run was not given is refused naming it (<see cref="RunDefinitionException"/>);
    /// an agent that does not read is refused with its problems.
    /// </summary>
    public static async Task<RunnerAgent> LoadAsync(IRunAgents agents, string name, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(agents);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var versions = new Dictionary<string, int>(StringComparer.Ordinal);
        var pending = new Queue<string>([$"{AgentDefinitions.Agent}:{name}"]);
        while (pending.TryDequeue(out var reference))
        {
            var key = reference.Split('@')[0];
            if (versions.ContainsKey(key)) continue;
            var (kind, item) = (key[..key.IndexOf(':', StringComparison.Ordinal)], key[(key.IndexOf(':', StringComparison.Ordinal) + 1)..]);
            if (kind is not (AgentDefinitions.Agent or AgentDefinitions.Skill)) continue;
            var definition = await agents.ReadAsync(kind, item, ct).ConfigureAwait(false);
            versions[key] = definition.Version;
            var folder = kind == AgentDefinitions.Agent ? $"{AgentProject.AgentsFolder}/{item}" : $"{AgentProject.SkillsFolder}/{item}";
            files[kind == AgentDefinitions.Agent ? $"{folder}/{AgentProject.DefinitionFile}" : $"{folder}/SKILL.md"] = definition.Manifest;
            foreach (var file in definition.Files)
            {
                var text = Encoding.UTF8.GetString(file.Content);
                if (file.Path.StartsWith(ProjectFolder + "/", StringComparison.Ordinal)) files.TryAdd(file.Path[(ProjectFolder.Length + 1)..], text);
                else files[$"{folder}/{file.Path}"] = text;
            }
            foreach (var next in definition.DependsOn) pending.Enqueue(next);
        }

        return new RunnerAgent(agents, name, files, versions);
    }

    /// <summary>The evaluation cases of the agent (<c>tests/evaluation/*.yml</c> of its folder), read; a case that does not read is left out with its problems.</summary>
    public (IReadOnlyList<EvaluationCase> Cases, IReadOnlyList<ConfigDiagnostic> Problems) EvaluationCases()
    {
        var files = _files;
        var cases = new List<EvaluationCase>();
        var problems = new List<ConfigDiagnostic>();
        var folder = $"{AgentProject.AgentsFolder}/{Name}/{AgentProject.EvaluationFolder}/";
        foreach (var (path, text) in files.Where(f => f.Key.StartsWith(folder, StringComparison.Ordinal) && (f.Key.EndsWith(".yml", StringComparison.Ordinal) || f.Key.EndsWith(".yaml", StringComparison.Ordinal))).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var loaded = EvaluationCaseLoader.Load(text, path);
            if (loaded.Ok) cases.Add(loaded.Case!);
            else problems.AddRange(loaded.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error));
        }
        return (cases, problems);
    }

    /// <summary>
    /// Puts <paramref name="task"/> to the agent as one conversation with the tools <paramref name="tools"/> (the agent is offered those its definition names) and gives what it answered. A tool's failure is a result the model acts on;
    /// a model that cannot be reached throws the connection API's exception.
    /// </summary>
    public async Task<RunnerAgentAnswer> RunAsync(string task, IReadOnlyList<AgentTool> tools, CancellationToken ct = default)
    {
        var prepared = Prepare(tools, out var models);
        try
        {
            var calls = new List<RecordedToolCall>();
            var options = prepared.Options with { AfterCall = (call, outcome) => { lock (calls) calls.Add(new RecordedToolCall(call.Tool, call.Arguments.ToJsonString(), outcome.Text, outcome.IsError)); } };
            var result = await new AgentRunner(prepared.Client, prepared.Tools).RunAsync([new ChatMessage(ChatRole.User, task)], prepared.Context, options, ct).ConfigureAwait(false);
            return new RunnerAgentAnswer(result.Text, result.Stop, result.StopMessage, result.Usage, models.Values.Sum(m => m.Cost), calls, prepared.Client.LastModel);
        }
        finally
        {
            foreach (var model in models.Values) await model.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>The agent ready for one conversation: its model, its tools (with its skills and subagents), its options and context, and the knowledge it is given.</summary>
    internal sealed record Prepared(HostedChatClient Client, IReadOnlyList<AgentTool> Tools, AgentRunOptions Options, AgentRunContext Context, IReadOnlyList<string> Given);

    /// <summary>Builds the conversation's agent; <paramref name="models"/> collects every model it may open (the agent's and its subagents'), which the caller closes.</summary>
    internal Prepared Prepare(IReadOnlyList<AgentTool> tools, out Dictionary<string, HostedChatClient> models)
    {
        var opened = new Dictionary<string, HostedChatClient>(StringComparer.Ordinal);
        models = opened;
        HostedChatClient ModelOf(string agent) => opened.TryGetValue(agent, out var m) ? m : opened[agent] = new HostedChatClient(_agents, agent);

        var context = new AgentRunContext("runner", Name, Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var limits = new RunLimits(Definition.Limits, LimitSet.None, LimitSet.None, null, new InMemoryUsageLedger());
        var declared = Declared(Definition, tools);
        var skills = new SkillCatalog(Project.Skills.Where(s => Definition.Skills.Contains(s.Name, StringComparer.Ordinal)));
        var offered = new List<AgentTool>(declared);
        if (skills.Skills.Count > 0) offered.Add(skills.Tool(context));
        offered.AddRange(SubagentTools.For(Definition, declared, context, sub => Setup(sub, tools, ModelOf), _ => null, null, limits));

        var agent = Project.Agent(Name)!;
        var (system, record, given) = Assemble(agent, Definition, skills);
        var client = ModelOf(Name);
        client.ContextRecord = record;
        var options = new AgentRunOptions { InstructionsForTurn = _ => system, Limits = limits };
        return new Prepared(client, offered, options, context, given);
    }

    private (string System, string Record, IReadOnlyList<string> Given) Assemble(ProjectAgent agent, AgentDefinition definition, SkillCatalog skills)
    {
        var sources = Project.SourcesOf(agent);
        var bound = BoundKnowledgeProvider.Bind(definition, sources, [.. AgentScopes.InPlay(definition)]);
        var references = BoundKnowledgeProvider.AlwaysGiven(definition, sources);
        var assembled = ContextAssembler.Assemble(new ContextInputs([], agent.Instructions, bound, [], references, skills.Offers));
        return (assembled.SystemText, assembled.RecordLine, [.. assembled.Record.Select(r => $"{r.Id}@{r.Version}")]);
    }

    /// <summary>A subagent as the runtime runs it: its definition and version from what the run was given, its own model, its instructions and the tools it names.</summary>
    private SubagentSetup? Setup(string name, IReadOnlyList<AgentTool> tools, Func<string, HostedChatClient> modelOf)
    {
        if (Project.Agent(name) is not { Definition: { } definition } agent || !_versions.TryGetValue($"{AgentDefinitions.Agent}:{name}", out var version)) return null;
        var (system, _, _) = Assemble(agent, definition, new SkillCatalog(Project.Skills.Where(s => definition.Skills.Contains(s.Name, StringComparer.Ordinal))));
        return new SubagentSetup(definition, version.ToString(System.Globalization.CultureInfo.InvariantCulture), modelOf(name), system, Declared(definition, tools));
    }

    /// <summary>The tools a definition names, from those the job gives; a named tool the job does not give answers that the task has none of that name.</summary>
    private static IReadOnlyList<AgentTool> Declared(AgentDefinition definition, IReadOnlyList<AgentTool> tools) =>
        [.. definition.Tools.Select(t => tools.FirstOrDefault(g => g.Name == t.ToolName) ?? Missing(t))];

    private static AgentTool Missing(AgentToolRef tool) => new(tool.ToolName, $"{tool.Kind} {tool.Name}", Traits.ReadsDefinitions, new JsonObject { ["type"] = "object" }, $"{tool.Kind} {tool.Name}",
        (_, _) => Task.FromResult(new ToolOutcome($"This task gives the agent no tool '{tool.ToolName}': the job that runs the agent offers only the tools it was written with.", true)));

    private static string Problems(AgentProject project) =>
        string.Join(" ", project.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).Select(d => d.ToString()).DefaultIfEmpty("its definition is missing."));
}

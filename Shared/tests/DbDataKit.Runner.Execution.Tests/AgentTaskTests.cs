using System.Collections.Concurrent;
using System.Net;
using System.Text;
using DbDataKit.Agents;
using DbDataKit.Connections;
using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Connectors;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Secrets;
using DbDataKit.State;

namespace DbDataKit.Runner.Execution.Tests;

/// <summary>
/// An agent in a Runner task, with the real executor, task host and job process: the package's run is given the agent active in its channel and the model its slot is bound to; the job runs the agent with a tool of its own; the
/// runner opens the model with the key it holds (a recorded provider answers, so no live model is needed), and records each model call as a turn of a conversation with what the turn was given. The key never reaches the job.
/// The agent's evaluation set runs the same way, and the runner keeps its scores.
/// </summary>
public sealed class AgentTaskTests
{
    private const string ModelKey = "model-key-5e21c9a0";
    private const string Channel = ExecutorHarness.Channel;

    public static TheoryData<string> Engines => ExecutionEngines.Engines;

    private const string AgentYaml = """
        agent: 1
        name: triage
        audience: back-end
        model: {slot: default}
        instructions: [instructions.md]
        tools:
          - command: order show
        """;

    private const string Case = """
        evaluation: 2
        name: late-order
        task: Is order 17 late?
        fixtures:
          order_show: "order 17: shipped late"
        expect:
          - tools-called: [order_show]
          - answer-contains: late
        """;

    /// <summary>A model provider that answers from a recording of Anthropic's Messages API, in order, and keeps the key and body of every request.</summary>
    private sealed class RecordedProvider : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<string> _answers;

        public RecordedProvider(params string[] answers)
        {
            _answers = new ConcurrentQueue<string>(answers);
            (_listener, Port) = DbDataKit.Testing.TestPorts.StartHttpListener(port => $"http://127.0.0.1:{port}/");
            _ = Task.Run(Serve);
        }

        public int Port { get; }

        public ConcurrentQueue<(string Key, string Path, string Body)> Requests { get; } = new();

        private async Task Serve()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
                using (var reader = new StreamReader(context.Request.InputStream))
                    Requests.Enqueue((context.Request.Headers["x-api-key"] ?? "", context.Request.Url!.AbsolutePath, await reader.ReadToEndAsync()));
                var answer = _answers.TryDequeue(out var next) ? next : """{"type":"error","error":{"type":"invalid_request_error","message":"no recorded answer left"}}""";
                context.Response.StatusCode = next is null ? 400 : 200;
                context.Response.ContentType = "application/json";
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(answer));
                context.Response.Close();
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Close();
        }
    }

    /// <summary>The recorded answer that calls <c>order_show</c>, then the one that answers in text, as the Messages API writes them.</summary>
    private static readonly string[] LateOrder =
    [
        """{"id":"msg_1","type":"message","role":"assistant","model":"claude-test","content":[{"type":"tool_use","id":"toolu_1","name":"order_show","input":{"id":"17"}}],"stop_reason":"tool_use","usage":{"input_tokens":120,"output_tokens":30}}""",
        """{"id":"msg_2","type":"message","role":"assistant","model":"claude-test","content":[{"type":"text","text":"Order 17 shipped late."}],"stop_reason":"end_turn","usage":{"input_tokens":180,"output_tokens":12}}""",
    ];

    private sealed record Setup(ExecutorHarness Harness, DefinitionPublisher Publisher, RecordedProvider Provider) : IDisposable
    {
        public void Dispose()
        {
            Harness.Dispose();
            Provider.Dispose();
        }
    }

    private static Setup Start(string engine, RecordedProvider provider)
    {
        var secrets = new SecretResolverChain([new EnvSecretProvider(n => n == "MODEL_KEY" ? ModelKey : null)]);
        var catalog = new InMemoryConnectionCatalog(
        [
            new ConnectionDefinition
            {
                Name = "claude", Kind = ConnectionKinds.ModelProvider, Endpoint = $"http://127.0.0.1:{provider.Port}",
                ModelProvider = new ModelProviderSpec { Provider = "anthropic", Purpose = "chat", Models = [new ModelSpec { Id = "claude-test", Price = new PriceSpec { Input = 3m, Output = 15m } }] },
                SignIn = new SignInSpec { Method = "api_key", KeySecret = "env:MODEL_KEY" },
            },
        ]);
        var gate = new OutboundGate(OutboundList.Parse([$"http://127.0.0.1:{provider.Port}"], "test"), "runner");
        DefinitionPublisher? publisher = null;
        var harness = new ExecutorHarness(engine, s =>
        {
            s.Slots = (db, redactor) =>
            {
                publisher = new DefinitionPublisher(db, RunnerPackages.Kinds(), new PayloadStore(db), "runner");
                return new RunnerSlotResolver(publisher, catalog, secrets, redactor);
            };
            s.Connectors = slots => new RunnerConnectorRuntime(catalog, secrets, slots, new ConnectorRuntimeOptions { Outbound = gate });
        }, [PayloadStore.Module, AgentsModule.GroupModule]);
        return new Setup(harness, publisher!, provider);
    }

    /// <summary>Publishes the agent with its instructions and evaluation case, its model slot bound to the recorded provider in the channel.</summary>
    private static void PublishAgent(DefinitionPublisher publisher, StateDatabase database)
    {
        var artifacts = new PublishArtifacts(new PayloadStore(database), publisher, "test");
        publisher.Bind(Channel, AgentDefinitions.Agent, "triage", AgentDefinitions.SlotName("default"), "claude/claude-test", "test");
        publisher.Publish(new PublishRequest(AgentDefinitions.Agent, "triage", AgentYaml, "test", Channel, PublishMode.Serve, Artifacts:
        [
            artifacts.Add("instructions.md", Encoding.UTF8.GetBytes("You triage orders. Look an order up before you answer."), "text/markdown"),
            artifacts.Add("tests/evaluation/late-order.yml", Encoding.UTF8.GetBytes(Case), "application/yaml"),
        ]));
    }

    /// <summary>Stores a version of the package <see cref="AgentsPackage.Name"/> published by <paramref name="publishedBy"/>, as the runner's install does (or a publisher would, were the name not refused), and gives its number as text.</summary>
    private static string PublishAgentsPackage(DefinitionPublisher publisher, StateDatabase database, string publishedBy)
    {
        var assembly = new PublishArtifacts(new PayloadStore(database), publisher, publishedBy).Add(AgentsPackage.Assembly, Encoding.UTF8.GetBytes(publishedBy), "application/octet-stream");
        return publisher.Publish(new PublishRequest(RunnerPackages.Kind, AgentsPackage.Name, BuiltInPackages.Agents(), publishedBy, Channel, PublishMode.Serve, Artifacts: [assembly]))
            .Version.Version.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<(TaskRunResult Result, string Log)> RunAsync(ExecutorHarness h, DefinitionPublisher publisher, string task, string package, IReadOnlyDictionary<string, string> inputs, IReadOnlyList<string> dependsOn, string? version = null)
    {
        var given = RunDefinitions.Resolve(new DefinitionStore(h.Database), publisher, Channel, RunDefinitions.Roots(package, dependsOn, inputs));
        var request = await h.SampleRequest(task, r => r.Inputs = inputs);
        request = request with { Task = new TaskRef(package, Channel, task), Definitions = given.Definitions, AgentModels = given.AgentModels };
        if (version is not null) request = request with { PackageVersion = version };
        var result = await h.Executor.RunAsync(request, CancellationToken.None);
        return (result, string.Join("\n", h.Log(request.RunId!.Value).Select(l => l.Message)));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_runs_an_agent_on_the_model_the_runner_holds_and_the_runner_records_each_turn(string engine)
    {
        using var s = Start(engine, new RecordedProvider(LateOrder));
        PublishAgent(s.Publisher, s.Harness.Database);

        var (result, log) = await RunAsync(s.Harness, s.Publisher, "agent", ExecutorHarness.Package, new Dictionary<string, string> { ["agent"] = "triage", ["task"] = "Is order 17 late?" }, ["agent:triage"]);

        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");
        Assert.Contains("given: agent:triage@1", log);
        Assert.Contains("agent triage@1 stop: Completed", log);
        Assert.Contains("agent answer: Order 17 shipped late.", log);
        Assert.Contains("agent model: claude/claude-test", log);
        Assert.Contains("agent calls: order_show=", log);

        // the runner called the provider with the key it holds, twice: the tool call, then the answer with the tool's result
        var requests = s.Provider.Requests.ToList();
        Assert.Equal(2, requests.Count);
        Assert.All(requests, r => Assert.Equal((ModelKey, "/v1/messages"), (r.Key, r.Path)));
        Assert.Contains("shipped late", requests[1].Body);
        Assert.DoesNotContain(ModelKey, log);

        // one conversation of the agent, origin runner, with a turn per model call: the model, the tokens, the price and what the turn was given
        var agents = new AgentStore(s.Harness.Database);
        var conversation = Assert.Single(agents.Conversations(agent: "triage"));
        Assert.Equal((AgentStore.RunnerOrigin, "1", Channel), (conversation.Origin, conversation.AgentVersion, conversation.Channel));
        var turns = agents.Turns(conversation.Id);
        Assert.Equal([1, 2], turns.Select(t => t.Turn));
        Assert.All(turns, t => Assert.Equal("claude/claude-test", t.Model));
        Assert.Equal((120L, 30L), (turns[0].InputTokens, turns[0].OutputTokens));
        Assert.Equal((120m * 3 + 30m * 15) / 1_000_000m, turns[0].Cost);
        Assert.Contains("instructions.md", turns[0].ContextRecord);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_reads_only_the_agents_it_was_given_and_a_channel_that_cannot_give_one_is_named(string engine)
    {
        using var s = Start(engine, new RecordedProvider());
        PublishAgent(s.Publisher, s.Harness.Database);

        // a package that does not depend on the agent is given nothing: the runner refuses the read, naming the agent
        var (result, log) = await RunAsync(s.Harness, s.Publisher, "agent", ExecutorHarness.Package, new Dictionary<string, string> { ["agent"] = "triage", ["task"] = "Hello" }, []);
        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");
        Assert.Contains("refused: The agent 'triage' is not one this run was given", log);
        Assert.Empty(s.Provider.Requests);

        // a channel that does not serve the agent, or whose model slot binding was removed, cannot give it to a run: the run fails before it starts, naming what is missing
        var store = new DefinitionStore(s.Harness.Database);
        var inactive = Assert.Throws<RunDefinitionsException>(() => RunDefinitions.Resolve(store, s.Publisher, "test", ["agent:triage"]));
        Assert.Equal("The run needs the agent 'triage', which is not active in channel 'test'. Publish it to this runner and activate it in 'test'.", inactive.Message);
        Assert.True(s.Publisher.Unbind(Channel, AgentDefinitions.Agent, "triage", AgentDefinitions.SlotName("default"), "test"));
        var unbound = Assert.Throws<RunDefinitionsException>(() => RunDefinitions.Resolve(store, s.Publisher, Channel, ["agent:triage"]));
        Assert.Equal($"The agent 'triage' needs its slot 'model:default' bound to a model in channel '{Channel}': bind it to a model-provider connection and a model (connection/model).", unbound.Message);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task The_built_in_package_runs_an_agents_evaluation_set_and_the_runner_keeps_the_scores(string engine)
    {
        using var s = Start(engine, new RecordedProvider(LateOrder));
        PublishAgent(s.Publisher, s.Harness.Database);

        var installed = PublishAgentsPackage(s.Publisher, s.Harness.Database, BuiltInPackageNames.Installer);

        var (result, log) = await RunAsync(s.Harness, s.Publisher, "evaluate", AgentsPackage.Name, new Dictionary<string, string> { [AgentsPackage.AgentInput] = "triage" }, [], installed);

        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");
        Assert.Contains("score 1, 1 of 1 passed, model claude/claude-test", log);
        var kept = new EvaluationStore(s.Harness.Database).Latest("triage", "1", Channel);
        Assert.NotNull(kept);
        Assert.Equal((1m, 1, 1, "runner", "claude/claude-test"), (kept.Score, kept.Passed, kept.Total, kept.Trigger, kept.Model));
        var only = Assert.Single(new EvaluationStore(s.Harness.Database).Run(kept.Id)!.Cases);
        Assert.Equal(("late-order", true), (only.Name, only.Passed));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task Only_the_built_in_package_keeps_an_evaluation(string engine)
    {
        using var s = Start(engine, new RecordedProvider(LateOrder));
        PublishAgent(s.Publisher, s.Harness.Database);

        var (result, log) = await RunAsync(s.Harness, s.Publisher, "evaluate", ExecutorHarness.Package, new Dictionary<string, string> { ["agent"] = "triage" }, ["agent:triage"]);

        Assert.NotEqual(TaskEndState.Succeeded, result.End.State);
        Assert.Contains($"Only a run of the runner's built-in package {AgentsPackage.Name}, as the runner installed it from its own program, keeps an evaluation", log + result.End.Failure);
        Assert.Null(new EvaluationStore(s.Harness.Database).Latest("triage", "1", Channel));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_package_a_publisher_sent_under_the_built_in_name_cannot_record_a_score(string engine)
    {
        using var s = Start(engine, new RecordedProvider(LateOrder));
        PublishAgent(s.Publisher, s.Harness.Database);
        // the runner's publish refuses the name (RunnerAgentsTests); a version stored under it by anyone but the runner still keeps no score
        var forged = PublishAgentsPackage(s.Publisher, s.Harness.Database, "mallory");

        var (result, log) = await RunAsync(s.Harness, s.Publisher, "evaluate", AgentsPackage.Name, new Dictionary<string, string> { [AgentsPackage.AgentInput] = "triage" }, [], forged);

        Assert.NotEqual(TaskEndState.Succeeded, result.End.State);
        Assert.Contains($"{AgentsPackage.Name}/{Channel}/evaluate version {forged} is not one", log + result.End.Failure);
        Assert.Null(new EvaluationStore(s.Harness.Database).Latest("triage", "1", Channel));
    }
}

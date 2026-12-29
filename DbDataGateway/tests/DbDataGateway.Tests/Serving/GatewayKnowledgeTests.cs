using System.Text;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.State;
using DbDataKit.Knowledge;
using DbDataKit.Knowledge.Cli;
using DbDataKit.Knowledge.Onnx;
using DbDataKit.Serving;
using DbDataKit.State;
using DbDataKit.Testing.State;
using Microsoft.Extensions.AI;

namespace DbDataGateway.Tests.Serving;

/// <summary>
/// The Gateway's knowledge module on the group's state (SQL Server and PostgreSQL; vectors where the engine holds them): a knowledge project published to the group is staged on every instance of the module, each reports ready, the last
/// to be ready activates it, the follower switches the channel to the new index at once, and a rollback serves the previous index again without embedding anything. A version with a file that does not check is reported failed naming the file
/// and line, and the version served keeps serving.
/// </summary>
public sealed class GatewayKnowledgeTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "dbgateway-knowledge-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly TestStateDatabases _databases = new();

    public void Dispose()
    {
        _databases.Dispose();
        DbDataGateway.Tests.Config.TestFolder.Delete(_directory);
    }

    private sealed class Caller : IKnowledgeCaller
    {
        public string? Audience => "back-end";

        public bool MayRead(KnowledgeSubject subject) => subject.Type == "semantic-model" && subject.Name == "Sales";
    }

    private static SubjectCatalog Catalog() => new SubjectCatalog().Add("semantic-model", "Sales");

    private static string Item(string title, string body) => $"---\nknowledge: 1\ntitle: {title}\nrole: reference\nabout:\n  - semantic-model: Sales\nowner: finance-data\n---\n{body}\n";

    private static readonly (string, string) Revenue = ("revenue.md", Item("Revenue", "# Revenue\n\nRevenue means net revenue after returns and discounts."));
    private static readonly (string, string) RevenueWithVat = ("revenue.md", Item("Revenue", "# Revenue\n\nRevenue means net revenue after returns, discounts and VAT."));
    private static readonly (string, string) Margin = ("margin.md", Item("Margin", "# Margin\n\nMargin is revenue less the cost of goods."));
    private static readonly (string, string) Orders = ("orders.md", Item("Orders", "# Orders\n\nAn order is counted when it ships, not when it is placed."));

    private sealed record Group(StateDatabase State, bool Vectors, DefinitionPublisher Publisher, PayloadStore Payloads, FakeEmbeddingGenerator Embedder, GatewayKnowledge First, GatewayKnowledge Second, DefinitionFollower Follower)
    {
        public async Task<string[]> Found(string question)
        {
            var result = await First.Module.Reader(new Caller(), Catalog(), null, KnowledgeSearchMode.Words).SearchAsync(question, "prod", null, null, default);
            return [.. result.Hits.Select(h => h.ItemId)];
        }
    }

    private Group Open(string engine)
    {
        var settings = _databases.Add(engine, engine).ResolvedSettings;
        var state = GatewayState.Open(_directory, settings);
        var embedder = new FakeEmbeddingGenerator(32, "fake-1");
        var (index, vectors, problem) = GatewayState.OpenKnowledge(_directory, settings);
        string[] live = ["instance-a", "instance-b"];
        GatewayKnowledge Instance(string key) =>
            new(state, index, vectors, problem, () => key, () => live, () => new EmbeddingBinding(embedder, "fake/fake-1"));
        var first = Instance("instance-a");
        var second = Instance("instance-b");
        // one follower stands for both instances' followers: they read the same index tables, so what one switches the other serves
        var follower = new DefinitionFollower(new DefinitionStore(state), [first], (kind, name, version, ex) => throw new InvalidOperationException($"{kind} {name} {version}", ex));
        follower.Start();
        var payloads = new PayloadStore(state);
        return new Group(state, vectors, new DefinitionPublisher(state, ServingKinds.All, payloads, ServingKinds.TargetType), payloads, embedder, first, second, follower);
    }

    // what the Workspace or the console sends to the group's publish API: the manifest and each file an artifact by its hash, staged (the kind's default)
    private static int Publish(Group g, params (string Path, string Text)[] files)
    {
        var artifacts = new PublishArtifacts(g.Payloads, g.Publisher, "ada");
        var refs = files.Select(f => artifacts.Add(f.Path, Encoding.UTF8.GetBytes(f.Text), "text/markdown")).ToList();
        return g.Publisher.Publish(new PublishRequest(KnowledgeDefinitions.Kind, "sales", KnowledgeDefinitions.Manifest("sales"), "ada", Artifacts: refs)).Version.Version;
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task A_published_version_is_staged_on_every_instance_embedded_and_switched_and_a_rollback_serves_the_previous_index(string engine)
    {
        var g = Open(engine);
        if (engine == "postgres") Assert.True(g.Vectors, "the test PostgreSQL has pgvector, so the module embeds");
        Assert.Equal(PublishMode.Stage, ServingKinds.All.Require(KnowledgeDefinitions.Kind).DefaultMode);

        // version 1: the first instance stages it and is ready; nothing is served until the second is ready too
        Assert.Equal(1, Publish(g, Revenue, Margin, Orders));
        var first = await g.First.PassAsync();
        Assert.Equal(3, Assert.Single(first.Staged).Items);
        Assert.Empty(first.Activated);
        g.Follower.Poll();
        Assert.Empty(await g.Found("returns discounts"));
        var second = await g.Second.PassAsync();
        Assert.Equal([("sales", 1)], second.Activated);
        Assert.Equal(1, g.Publisher.Head(KnowledgeDefinitions.Kind, "sales")!.Active);
        g.Follower.Poll();
        Assert.Equal(["revenue.md"], await g.Found("returns discounts"));
        var probe = g.Vectors ? 1 : 0;                                                     // the first use of a model embeds one sample to learn its dimensions
        Assert.Equal(g.Vectors ? 3 + probe : 0, g.Embedder.Embedded);

        // version 2 changes one item: staged beside version 1, which keeps serving; only the changed chunk is embedded
        Assert.Equal(2, Publish(g, RevenueWithVat, Margin, Orders));
        var staged = Assert.Single((await g.First.PassAsync()).Staged);
        Assert.Equal((3, 2), (staged.Items, staged.Unchanged));
        if (g.Vectors) Assert.Equal((2, 1), (staged.ChunksCopied, staged.ChunksEmbedded));
        g.Follower.Poll();
        Assert.Empty(await g.Found("VAT"));
        Assert.Equal([("sales", 2)], (await g.Second.PassAsync()).Activated);
        g.Follower.Poll();
        Assert.Equal(["revenue.md"], await g.Found("VAT"));
        var health = Assert.Single(g.First.Module.Health());
        Assert.Equal(("sales", 2, 3), (health.Project, health.Version, health.Items));
        if (g.Vectors) Assert.Equal(("fake/fake-1", true), (health.Model, health.VectorsComplete));
        Assert.Equal(g.Vectors ? 4 + probe : 0, g.Embedder.Embedded);

        // the status each instance reported is the group's record of the stage
        Assert.All(g.Publisher.Status.List(KnowledgeDefinitions.Kind, "sales", "prod"), s => Assert.Equal((2, InstanceStates.Ready), (s.Version, s.State)));

        // a rollback serves the previous index, which is still there: nothing is staged or embedded again
        g.Publisher.Rollback(KnowledgeDefinitions.Kind, "sales", "ada");
        g.Follower.Poll();
        Assert.Empty(await g.Found("VAT"));
        Assert.Equal(["revenue.md"], await g.Found("returns discounts"));
        Assert.Equal(1, Assert.Single(g.First.Module.Health()).Version);
        if (g.Vectors) Assert.True(Assert.Single(g.First.Module.Health()).VectorsComplete);
        Assert.Empty((await g.First.PassAsync()).Staged);
        Assert.Equal(g.Vectors ? 4 + probe : 0, g.Embedder.Embedded);
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task A_version_with_a_file_that_does_not_check_is_reported_failed_naming_file_and_line_and_the_served_version_keeps_serving(string engine)
    {
        var g = Open(engine);
        Publish(g, Revenue);
        await g.First.PassAsync();
        await g.Second.PassAsync();
        g.Follower.Poll();

        // a publisher that did not run the checks stores an item whose role is not one the format knows
        Publish(g, Revenue, ("bad.md", Item("Bad", "Text.").Replace("role: reference", "role: rumour")));
        var pass = await g.First.PassAsync();
        var (project, version, reason) = Assert.Single(pass.Refused);
        Assert.Equal(("sales", 2), (project, version));
        Assert.Contains("bad.md:", reason);
        await g.Second.PassAsync();
        Assert.Empty(pass.Activated);
        Assert.Equal(1, g.Publisher.Head(KnowledgeDefinitions.Kind, "sales")!.Active);
        Assert.Contains(g.Publisher.Status.List(KnowledgeDefinitions.Kind, "sales", "prod"), s => s.State == InstanceStates.Failed && s.Error!.Contains("bad.md"));

        // a failed version is not staged again at every pass
        Assert.Empty((await g.First.PassAsync()).Refused);
        g.Follower.Poll();
        Assert.Equal(["revenue.md"], await g.Found("returns discounts"));
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task The_module_is_a_name_of_modules_and_its_health_says_why_an_index_is_not_embedded(string engine)
    {
        Assert.Contains(GatewayModules.Knowledge, GatewayModules.Known);
        var state = GatewayState.Open(_directory, _databases.Add(engine, engine).ResolvedSettings);
        var unusable = new GatewayKnowledge(state, state, false, "the engine holds no vectors", () => "a", () => ["a"], () => null, () => "the model cannot be used");
        Assert.Equal(ServingHealthState.Down, unusable.Health().State);
        await unusable.StartAsync(null!);
        Assert.Equal(new ServingHealth(ServingHealthState.Degraded, "the model cannot be used"), unusable.Health());
        var words = new GatewayKnowledge(state, state, false, "the engine holds no vectors", () => "a", () => ["a"], () => null);
        await words.StartAsync(null!);
        Assert.Equal(new ServingHealth(ServingHealthState.Ok, "searched by words only: the engine holds no vectors"), words.Health());
    }

    // a model the test stands in for the built-in one: it counts the texts it embeds, can hold a call until the test lets it go, and says when it was released
    private sealed class HeldModel : IEmbeddingGenerator<string, Embedding<float>>
    {
        private readonly FakeEmbeddingGenerator _inner = new(32, "fake-1");

        public TaskCompletionSource? Hold { get; set; }

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Released { get; private set; }

        public int Embedded => _inner.Embedded;

        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
        {
            Assert.False(Released, "a released model is never called");
            Entered.TrySetResult();
            if (Hold is { } hold) await hold.Task.WaitAsync(cancellationToken);
            return await _inner.GenerateAsync(values, options, cancellationToken);
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() => Released = true;
    }

    private sealed record Bound(StateDatabase State, bool Vectors, string Config, DbDataGateway.Server.Management.GatewayDefinitionsManagement Api, GatewayEmbeddings Embeddings, HeldModel Model, GatewayKnowledge Knowledge, DefinitionFollower Follower)
    {
        public int Opened { get; set; }
    }

    // a group whose bindings are the configuration folder's gateway/bindings.yaml, with the management API that writes it and one instance of the module embedding with what the channel binds
    private Bound OpenBound(string engine, bool publishFiles = true)
    {
        var settings = _databases.Add(engine, engine).ResolvedSettings;
        var state = GatewayState.Open(_directory, settings);
        var config = Path.Combine(_directory, "config");
        Directory.CreateDirectory(config);
        var copy = new DbDataKit.Config.Git.LocalConfigCopy(config, [""]);
        DbDataGateway.Server.Management.GatewayDefinitionsManagement.UseBindings(state, copy);
        var api = new DbDataGateway.Server.Management.GatewayDefinitionsManagement(state, copy, hooks: [new DbDataGateway.Server.Management.EmbeddingModelKindHook()]);
        var model = BuiltInEmbeddingModels.Find(BuiltInEmbeddingModels.MiniLm)!;
        // the files stand in a version of their own: the real ones are 90 MB, and the publish's checks of their hashes are ModelFiles' tests
        if (publishFiles) new DefinitionStore(state).Publish(ModelFiles.Kind, ModelFiles.NameOf(model), ModelFiles.Manifest(model), "ada");
        var payloads = new PayloadStore(state);
        var held = new HeldModel();
        Bound? bound = null;
        var embeddings = new GatewayEmbeddings(new DefinitionStore(state), new DefinitionPublisher(state, ServingKinds.All, payloads, ServingKinds.TargetType), payloads, Path.Combine(_directory, "models"),
            load: (_, m) => { Assert.Equal(model, m); bound!.Opened++; return held; });
        var (index, vectors, problem) = GatewayState.OpenKnowledge(_directory, settings);
        var knowledge = new GatewayKnowledge(state, index, vectors, problem, () => "instance-a", () => ["instance-a"], embeddings.Current, () => embeddings.Problem);
        var follower = new DefinitionFollower(new DefinitionStore(state), [knowledge], (kind, name, version, ex) => throw new InvalidOperationException($"{kind} {name} {version}", ex));
        follower.Start();
        bound = new Bound(state, vectors, config, api, embeddings, held, knowledge, follower);
        return bound;
    }

    private static int PublishProject(StateDatabase state, params (string Path, string Text)[] files)
    {
        var payloads = new PayloadStore(state);
        var publisher = new DefinitionPublisher(state, ServingKinds.All, payloads, ServingKinds.TargetType);
        var artifacts = new PublishArtifacts(payloads, publisher, "ada");
        var refs = files.Select(f => artifacts.Add(f.Path, Encoding.UTF8.GetBytes(f.Text), "text/markdown")).ToList();
        return publisher.Publish(new PublishRequest(KnowledgeDefinitions.Kind, "sales", KnowledgeDefinitions.Manifest("sales"), "ada", Artifacts: refs)).Version.Version;
    }

    private static int Status(DbDataGateway.Server.Management.GatewayDefinitionsManagement api, string method, string route, string? body = null) =>
        api.Handle(method, route, body, DbDataGateway.Server.Management.ManagementCaller.Local("root")).Status;

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task A_channel_with_no_embeddings_binding_answers_by_words_binding_the_built_in_model_embeds_and_unbinding_returns_to_words(string engine)
    {
        var g = OpenBound(engine);
        using var _ = g.Embeddings;
        var route = $"/api/v1/bindings/prod/{ModelFiles.Kind}/{GatewayEmbeddings.Holder}";

        // the model's files are published, and nothing binds them: the channel's index answers by words, and that is no problem
        Assert.Null(g.Embeddings.Current());
        Assert.Null(g.Embeddings.Problem);
        Assert.Equal(1, PublishProject(g.State, Revenue, Margin));
        var unbound = Assert.Single((await g.Knowledge.PassAsync()).Staged);
        Assert.Equal(0, unbound.ChunksEmbedded);
        g.Follower.Poll();
        Assert.Equal(0, g.Model.Embedded);

        // binding builtin/all-minilm-l6-v2 in the slot embeddings writes the configuration folder's bindings file, and the next pass embeds the served version with it
        Assert.Equal(200, Status(g.Api, "PUT", route, $"{{\"slots\": {{\"{GatewayEmbeddings.Slot}\": \"{BuiltInEmbeddingModels.MiniLm}\"}}}}"));
        Assert.Contains($"\"embeddings\": \"{BuiltInEmbeddingModels.MiniLm}\"", File.ReadAllText(Path.Combine(g.Config, DbDataGateway.Server.Management.GatewayDefinitionsManagement.BindingsFile)));
        var binding = g.Embeddings.Current();
        Assert.True(binding is not null, g.Embeddings.Problem);
        Assert.Equal(BuiltInEmbeddingModels.MiniLm, binding.ModelId);
        Assert.Same(binding, g.Embeddings.Current());                                          // opened once per version
        Assert.Equal(1, g.Opened);
        var embedded = await g.Knowledge.PassAsync();
        if (g.Vectors) Assert.True(embedded.Embedded > 0, "the served version's chunks get vectors from the model bound now");
        Assert.Equal(g.Vectors, g.Model.Embedded > 0);

        // what a Gateway cannot run is refused when it is bound, naming why, and the file keeps the binding it had
        Assert.Equal(400, Status(g.Api, "PUT", route, "{\"slots\": {\"embeddings\": \"ollama-eu/nomic-embed-text\"}}"));
        Assert.Equal(400, Status(g.Api, "PUT", route, "{\"slots\": {\"embeddings\": \"builtin/no-such-model\"}}"));
        Assert.Equal(400, Status(g.Api, "PUT", route, "{\"slots\": {\"chat\": \"builtin/all-minilm-l6-v2\"}}"));
        Assert.Equal(400, Status(g.Api, "PUT", $"/api/v1/bindings/prod/{ModelFiles.Kind}/all-minilm-l6-v2", "{\"slots\": {\"embeddings\": \"builtin/all-minilm-l6-v2\"}}"));
        Assert.Same(binding, g.Embeddings.Current());

        // unbinding returns the channel to words: the model is released, and a new version is staged without vectors
        Assert.Equal(200, Status(g.Api, "DELETE", route + "/" + GatewayEmbeddings.Slot));
        Assert.Null(g.Embeddings.Current());
        Assert.Null(g.Embeddings.Problem);
        Assert.True(g.Model.Released);
        Assert.Equal(2, PublishProject(g.State, RevenueWithVat, Margin));
        var words = Assert.Single((await g.Knowledge.PassAsync()).Staged);
        Assert.Equal(0, words.ChunksEmbedded);
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public void A_bound_model_whose_files_are_not_published_to_the_channel_leaves_it_to_words_and_says_what_to_publish(string engine)
    {
        var g = OpenBound(engine, publishFiles: false);
        using var _ = g.Embeddings;
        Assert.Equal(200, Status(g.Api, "PUT", $"/api/v1/bindings/prod/{ModelFiles.Kind}/{GatewayEmbeddings.Holder}", $"{{\"slots\": {{\"embeddings\": \"{BuiltInEmbeddingModels.MiniLm}\"}}}}"));
        Assert.Null(g.Embeddings.Current());
        Assert.Contains("its files are not published to prod", g.Embeddings.Problem);
        Assert.Contains("all-minilm-l6-v2", g.Embeddings.Problem);
        Assert.Equal(0, g.Opened);
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task A_model_unbound_while_it_embeds_is_released_when_the_call_ends_and_is_not_called_again(string engine)
    {
        var g = OpenBound(engine);
        using var _ = g.Embeddings;
        Assert.Equal(200, Status(g.Api, "PUT", $"/api/v1/bindings/prod/{ModelFiles.Kind}/{GatewayEmbeddings.Holder}", $"{{\"slots\": {{\"embeddings\": \"{BuiltInEmbeddingModels.MiniLm}\"}}}}"));
        var binding = g.Embeddings.Current()!;
        g.Model.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = binding.Generator.GenerateAsync(["Revenue after returns."]);
        await g.Model.Entered.Task;

        // another thread unbinds the slot while the call embeds: the model stays until the call ends
        Assert.Equal(200, Status(g.Api, "DELETE", $"/api/v1/bindings/prod/{ModelFiles.Kind}/{GatewayEmbeddings.Holder}/{GatewayEmbeddings.Slot}"));
        Assert.Null(g.Embeddings.Current());
        Assert.False(g.Model.Released);
        g.Model.Hold.SetResult();
        Assert.Single(await call);
        Assert.True(g.Model.Released);

        // a call that starts after the model is released is refused, and the embedder counts that as the model being away, not as the chunk's fault
        await Assert.ThrowsAsync<ObjectDisposedException>(() => binding.Generator.GenerateAsync(["Margin."]));
    }

    /// <summary>The built-in model bound in the channel's slot, with its files published there: its files are written from the group's state, checked and run here. Runs where the model's files are (<c>DBDATAKIT_TEST_ONNX_MODEL</c>).</summary>
    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task The_built_in_model_bound_in_the_channel_is_the_one_it_embeds_with(string engine)
    {
        var files = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_ONNX_MODEL");
        Assert.SkipWhen(string.IsNullOrEmpty(files), "set DBDATAKIT_TEST_ONNX_MODEL to a folder with the built-in model's files to run it");
        var state = GatewayState.Open(_directory, _databases.Add(engine, engine).ResolvedSettings);
        var payloads = new PayloadStore(state);
        var publisher = new DefinitionPublisher(state, ServingKinds.All, payloads, ServingKinds.TargetType);
        var model = BuiltInEmbeddingModels.Find(BuiltInEmbeddingModels.MiniLm)!;
        Assert.Equal(["serving", "runner"], ServingKinds.All.Require(ModelFiles.Kind).TargetTypes);
        ModelFiles.Publish(publisher, new PublishArtifacts(payloads, publisher, "ada"), files!, model, "ada");
        using var embeddings = new GatewayEmbeddings(new DefinitionStore(state), publisher, payloads, Path.Combine(_directory, "models"));
        Assert.Null(embeddings.Current());                                                    // published, not bound
        publisher.BindSlots(DefinitionStore.Production, ModelFiles.Kind, GatewayEmbeddings.Holder, new Dictionary<string, string> { [GatewayEmbeddings.Slot] = model.Id }, new BindingChange("ada", "bind the built-in model"));
        var binding = embeddings.Current();
        Assert.NotNull(binding);
        Assert.Equal(model.Id, binding.ModelId);
        Assert.Same(binding, embeddings.Current());                                           // opened once per version
        var vectors = await binding.Generator.GenerateAsync(["Revenue after returns."]);
        Assert.Equal(model.Dimension, vectors[0].Vector.Length);

        publisher.Retire(ModelFiles.Kind, ModelFiles.NameOf(model), "ada");
        Assert.Null(embeddings.Current());
        Assert.Contains("not published", embeddings.Problem);
    }
}

using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Runner.Execution;
using DbDataKit.Sync.Engine.Runner;
using Microsoft.Data.Sqlite;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>
/// The set's own <c>discover</c> and <c>describe</c> started by a runner, as the console starts them for a connection whose driver is Sync's own: the engine's process reads the YAML-driver SQLite connection of
/// <see cref="SqliteYamlSet"/> and keeps its answer where the console reads the built-in package's, in a step named after the task and keyed by the run's id (a JSON payload for <c>discover</c>, a value for <c>describe</c>).
/// The runner's state is SQLite and the database is a file, so this needs no engine.
/// </summary>
public sealed class SetCatalogOnTheRunnerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-setcatalog-runner-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { /* a temp folder */ }
    }

    /// <summary>A package source of the engine's build output (<c>engine/</c>) and the repository (<c>repo/</c>), as a published version holds them.</summary>
    private string PackageSource()
    {
        var source = Path.Combine(_root, "source");
        SqliteYamlSet.Write(Path.Combine(source, "repo"));
        var engine = EngineBuildOutput();
        try { Directory.CreateSymbolicLink(Path.Combine(source, "engine"), engine); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var file in Directory.EnumerateFiles(engine, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(source, "engine", Path.GetRelativePath(engine, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target, overwrite: true);
            }
        }

        File.WriteAllText(Path.Combine(source, "package.yaml"), PackageManifestWriter.Write(RunnerRig.EngineManifest()));
        return source;
    }

    private static string EngineBuildOutput()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var framework = new DirectoryInfo(AppContext.BaseDirectory).Name;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "DbDataSync", "src", "DbDataSync.TaskRunner", "bin", configuration, framework);
            if (File.Exists(Path.Combine(candidate, SyncRuntime.Program + ".runtimeconfig.json"))) return candidate;
        }

        throw new InvalidOperationException("The engine's build output was not found above " + AppContext.BaseDirectory);
    }

    private static TaskRunRequest Request(TaskRunRequest drain, string task, Dictionary<string, string> inputs) =>
        drain with { Task = new TaskRef(RunnerRig.Package, RunnerRig.Channel, task), Inputs = inputs, RunId = Guid.NewGuid(), Chain = Guid.CreateVersion7().ToString() };

    private static string Describe(RunnerRig rig, TaskRunResult result) => $"{result.End.State} (exit {result.ExitCode}); log:\n{rig.LogText(result.RunId)}";

    [Fact]
    public async Task Discover_and_describe_run_in_the_engines_process_and_keep_their_answers_keyed_by_the_run()
    {
        var source = PackageSource();
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, new Dictionary<string, string>());
        var drain = await rig.DrainRequestAsync(source, "unused");

        var discover = Request(drain, SetCatalogSteps.Discover, new() { ["connection"] = "lite", ["schemas"] = "", ["pattern"] = "", ["table"] = "", ["repo_dir"] = "repo" });
        var read = await rig.Executor.RunAsync(discover);
        Assert.True(read.End.State == TaskEndState.Succeeded && read.ExitCode == 0, Describe(rig, read));
        var step = Assert.Single(new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, SetCatalogSteps.Discover))).List(discover.Chain));
        Assert.Equal((SetCatalogSteps.Discover, read.RunId.ToString("D")), (step.Name, step.Key));
        JsonObject answer;
        using (var payload = new DbDataKit.State.PayloadStore(rig.Database).OpenRead(step.ResultPayload!.Value))
            answer = JsonNode.Parse(payload)!.AsObject();
        Assert.Equal("sqlite.generic", (string?)answer["engine"]);
        Assert.Null(answer["read"]);   // the console records which Runner and channel it asked
        Assert.Equal(["items", "notes"], answer["tables"]!.AsArray().Select(t => (string)t!["name"]!).Order());
        Assert.DoesNotContain("apple", answer.ToJsonString(), StringComparison.Ordinal);

        var describe = Request(drain, SetCatalogSteps.Describe, new() { ["connection"] = "lite", ["sql"] = "SELECT id, name FROM items", ["repo_dir"] = "repo" });
        var described = await rig.Executor.RunAsync(describe);
        Assert.True(described.End.State == TaskEndState.Succeeded && described.ExitCode == 0, Describe(rig, described));
        var value = Assert.Single(new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, SetCatalogSteps.Describe))).List(describe.Chain));
        Assert.Equal(described.RunId.ToString("D"), value.Key);
        var result = JsonNode.Parse(value.ResultJson!)!;
        Assert.Equal(["id", "name"], result["columns"]!.AsArray().Select(c => (string)c!["name"]!));
        Assert.Equal("WrappedZeroRowProbe", (string?)result["strategy"]);

        // a query that writes fails the run with the read-only policy's reason, and the table keeps its rows
        var writes = await rig.Executor.RunAsync(Request(drain, SetCatalogSteps.Describe, new() { ["connection"] = "lite", ["sql"] = "DELETE FROM items", ["repo_dir"] = "repo" }));
        Assert.Equal(TaskEndState.Failed, writes.End.State);
        Assert.Contains("read-only", rig.Run(writes.RunId).Run.Failure?.Message ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Discover_opens_the_connection_its_slot_is_bound_to_whatever_that_connection_is_named()
    {
        // Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections. The definition's file names a database that is not there; the channel binds the slot of `lite` to `lite-test`, whose
        // database is the real one. The discover reads the bound one, so it opened the connection through its slot.
        var source = PackageSource();
        var real = Path.Combine(source, "repo", "lite.db");
        var file = Path.Combine(source, "repo", "config", "connections", "lite.yaml");
        File.WriteAllText(file, File.ReadAllText(file).Replace(real, Path.Combine(_root, "not-there.db"), StringComparison.Ordinal));
        var slots = new LiteSlots(real);
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, new Dictionary<string, string>(), slots);
        var drain = await rig.DrainRequestAsync(source, "unused", connectionHandles: new Dictionary<string, string> { [ConnectionSlots.NameOf("lite")] = "lite-test" });

        var discover = Request(drain, SetCatalogSteps.Discover, new() { ["connection"] = "lite", ["schemas"] = "", ["pattern"] = "", ["table"] = "", ["repo_dir"] = "repo" });
        var read = await rig.Executor.RunAsync(discover);

        Assert.True(read.End.State == TaskEndState.Succeeded && read.ExitCode == 0, Describe(rig, read));
        Assert.Equal([(ConnectionSlots.NameOf("lite"), "lite-test")], slots.Asked);
        var step = Assert.Single(new DbDataKit.State.StepStore(rig.Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(rig.Database, new DbDataKit.Runner.TaskRef(RunnerRig.Package, RunnerRig.Channel, SetCatalogSteps.Discover))).List(discover.Chain));
        using var payload = new DbDataKit.State.PayloadStore(rig.Database).OpenRead(step.ResultPayload!.Value);
        Assert.Equal(["items", "notes"], JsonNode.Parse(payload)!["tables"]!.AsArray().Select(t => (string)t!["name"]!).Order());
    }

    /// <summary>Binds a slot to a SQLite connection of another name whose database is <paramref name="database"/>.</summary>
    private sealed class LiteSlots(string database) : DbDataKit.Runner.Protocol.Server.ISlotResolver
    {
        public List<(string Slot, string Connection)> Asked { get; } = [];

        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

        public Task<DbDataKit.Jobs.ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct)
        {
            lock (Asked) Asked.Add((slot, connection));
            return Task.FromResult(new DbDataKit.Jobs.ConnectionGrant
            {
                Slot = slot, Connection = connection, Role = role, Engine = "sqlite.generic", ConnectionString = "Mode=ReadWrite;Pooling=False", Database = database, AuthMode = "none",
            });
        }
    }
}

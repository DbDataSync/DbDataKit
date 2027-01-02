using System.Security.Cryptography;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.Runner.Execution;
using DbDataKit.Jobs;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Sync.Engine.Runner;
using DbDataKit.Testing.State;
using StateDb = DbDataKit.State.StateDatabase;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>A directory of files as an artifact source: what a published version is, for these tests (the files are listed by path and hash, and opened by path).</summary>
internal sealed class DirectorySource(string directory) : IArtifactSource
{
    public Task<IReadOnlyList<ArtifactFile>> ListAsync(string versionKey, CancellationToken cancellationToken = default)
    {
        var files = new List<ArtifactFile>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/');
            using var stream = File.OpenRead(path);
            files.Add(new ArtifactFile(relative, Convert.ToHexStringLower(SHA256.HashData(stream)), new FileInfo(path).Length));
        }

        return Task.FromResult<IReadOnlyList<ArtifactFile>>(files);
    }

    public Task<Stream> OpenAsync(ArtifactFile file, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream>(File.OpenRead(Path.Combine(directory, file.Path.Replace('/', Path.DirectorySeparatorChar))));
}

/// <summary>
/// A runner in a test (plan 28c E03): a state database of the runner's modules, made by the test state library (<see cref="TestStateDatabase"/>), on SQLite and, when the shared engines are up
/// (<c>DBDATAKIT_TEST_SQLSERVER</c>, <c>DBDATAKIT_TEST_POSTGRES</c> from <c>testenv.sh env dbdatakit</c>), on SQL Server and PostgreSQL; the protocol host on a real socket; and the executor that starts the engine as the process of an executable package. What is real is what the
/// runner does for a task: the token, the scratch directory, the environment, the read-only view of the package and the protocol; what is not is the scheduler, which E08 and E11 move.
/// </summary>
internal sealed class RunnerRig : IDisposable
{
    public const string Package = "sync-e03";
    public const string Channel = "prod";
    public const string Chain = "0197f0e0-0000-7000-8000-00000000d0e3";
    private readonly List<Action> _cleanups = [];
    private DefinitionSlots? _definitions;

    private RunnerRig(StateDb database, RunnerProtocolHost host, TaskExecutor executor, string dataDirectory)
    {
        Database = database;
        Host = host;
        Executor = executor;
        DataDirectory = dataDirectory;
    }

    public StateDb Database { get; }

    public RunnerProtocolHost Host { get; }

    public TaskExecutor Executor { get; }

    public string DataDirectory { get; }

    public RunStore Runs => new(Database, "runner");

    public RunnerEnvironment Environment => new(Database, Package, Channel);

    /// <summary>The runner's queue of the engine's own items (plan 28c E11), and the owner a drain's items are under: the package, the channel and the task.</summary>
    public DbDataKit.Scheduling.ModuleWorkQueueStore Work => new(Database, "runner.work");

    public string WorkOwner => DbDataKit.Runner.TaskDeployments.WorkOwner(Database, new DbDataKit.Runner.TaskRef(Package, Channel, "drain"));

    /// <summary>
    /// The engines this machine has: SQLite always, the servers when their variable is set. xunit v2 cannot skip a test while it runs, so an
    /// engine that is not up is left out of the theory.
    /// </summary>
    public static TheoryData<string> Engines
    {
        get
        {
            var engines = new TheoryData<string>();
            foreach (var engine in TestStateEngines.AllIds.Where(TestStateEngines.Available)) engines.Add(engine);
            return engines;
        }
    }

    /// <param name="engine">The runner's state engine.</param>
    /// <param name="logins">The passwords of the definition's connections, by the name of the variable a secret of the Sync secret store is read from (<c>DBDATAKIT_SECRET_...</c>): what the default binding (<see cref="DefinitionSlots"/>) answers a slot with. They are never in the engine's environment.</param>
    /// <param name="slots">What answers a task that opens a slot (<c>ResolveConnection</c>): the connection the run's channel binds it to; by default each slot is bound to the definition's own connection of the same name.</param>
    public static async Task<RunnerRig> StartAsync(string engine, IReadOnlyDictionary<string, string> logins, DbDataKit.Runner.Protocol.Server.ISlotResolver? slots = null)
    {
        var definitions = slots is null ? new DefinitionSlots(logins) : null;
        var cleanups = new List<Action>();
        DbDataKit.State.StateModule[] modules =
            [DbDataKit.State.ProgressModule.Module, DbDataKit.State.RunsModule.Module, DbDataKit.Scheduling.SchedulingModule.Module, DbDataKit.State.RunnerModule.Module, DbDataKit.State.DefinitionsModule.Module, DbDataKit.State.Tracking.TrackingModule.Module];
        var test = TestStateDatabase.Create(engine);
        cleanups.Add(test.Dispose);
        var database = test.Open(modules, DbDataKit.State.StateScope.Standalone);

        var data = Directory.CreateTempSubdirectory("dbdatasync-e03-data-").FullName;
        cleanups.Add(() => Directory.Delete(data, recursive: true));
        var host = await RunnerProtocolHost.StartAsync();
        var executor = new TaskExecutor(database, host, new TaskExecutorOptions
        {
            DataDirectory = data,
            DefaultMemoryMb = null,
            DefaultTimeout = TimeSpan.FromMinutes(20),
            Slots = slots ?? definitions,
        });
        var rig = new RunnerRig(database, host, executor, data) { _definitions = definitions };
        rig._cleanups.AddRange(cleanups);
        return rig;
    }

    /// <summary>
    /// A request for the task <c>drain</c> of a package published from <paramref name="source"/> (a directory with <c>engine/</c> and <c>repo/</c>): the files are materialized through the artifact cache into the
    /// read-only view the task runs from, like a published version. The view is made of copies, not links: the .NET host resolves a link to the file it points at and looks for the runtime configuration and the
    /// dependencies beside <i>that</i>, so <c>dotnet engine.dll</c> does not start from a view of links (what Windows gets anyway; plan 28c E04 and E05 meet it again).
    /// </summary>
    public async Task<TaskRunRequest> DrainRequestAsync(string source, string replication, int degreeOfParallelism = 1, Guid? runId = null, string chain = Chain, string? runtimeSource = null, bool runAll = false, TimeSpan? cancellationGrace = null, string? requests = null, IReadOnlyDictionary<string, string>? connectionHandles = null, IReadOnlyList<string>? mappings = null)
    {
        var cacheRoot = Directory.CreateTempSubdirectory("dbdatasync-e03-cache-").FullName;
        _cleanups.Add(() => Rewritable(cacheRoot));
        var version = await new ArtifactCache(Path.Combine(cacheRoot, "cache"), new DirectorySource(source), ArtifactLinkMode.Copy).MaterializeAsync("sync-e03@1");
        var configRoot = Path.Combine(source, "repo", "config");
        _definitions?.Add(configRoot);
        // as a runner starts a task of the set: every connection's slot bound, here to the definition's own connection of the same name unless the test binds them
        connectionHandles ??= Directory.Exists(Path.Combine(configRoot, "connections"))
            ? Directory.EnumerateFiles(Path.Combine(configRoot, "connections"), "*.yaml").Select(Path.GetFileNameWithoutExtension).ToDictionary(name => ConnectionSlots.NameOf(name!), name => name!, StringComparer.Ordinal)
            : new Dictionary<string, string>();
        // plan 28c E06: the engine as a runtime package of its own, its view beside the definition's, started as its manifest says (`dotnet {runtime}/bin/dbdatasync-runtime.dll`)
        var runtime = runtimeSource is null ? null
            : await new ArtifactCache(Path.Combine(cacheRoot, "runtime-cache"), new DirectorySource(runtimeSource), ArtifactLinkMode.Copy).MaterializeAsync("dbdatasync-runtime@1");
        var request = new TaskRunRequest
        {
            Task = new TaskRef(Package, Channel, "drain"),
            PackageDirectory = version.Directory,
            PackageVersion = "1.0.0",
            Launch = runtime is null
                ? new PackageLaunch(LaunchKind.Executable, Command: "dotnet", Args: ["{package}/engine/" + SyncRuntime.Program + ".dll"])
                : new PackageLaunch(LaunchKind.Executable, Command: "dotnet", Args: ["{runtime}/bin/" + SyncRuntime.Program + ".dll"]),
            RuntimeDirectory = runtime?.Directory,
            CancellationGrace = cancellationGrace ?? TimeSpan.FromSeconds(30),
            RunId = runId ?? Database.NewId(),
            Chain = chain,
            ConnectionHandles = connectionHandles,
            Inputs = new Dictionary<string, string>
            {
                ["replication"] = replication,
                ["degree_of_parallelism"] = degreeOfParallelism.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["run_all"] = runAll ? "true" : "false",
                // what an operator asked of the replication through the API (a verification, a reconcile, a bulk load), as the drain input says
                ["requests"] = requests ?? "",
            },
        };
        if (mappings is not null) request = request with { Inputs = new Dictionary<string, string>(request.Inputs) { ["mappings"] = System.Text.Json.JsonSerializer.Serialize(mappings) } };
        return request;
    }

    /// <summary>
    /// The manifest of the engine's package: generated from the job's types (28b K8), launched as an executable, so the tasks name no type (the engine's own entry starts the one the runner asks for). The
    /// schedule is the publisher's; none here, the tests run the task by hand.
    /// </summary>
    public static PackageManifest EngineManifest()
    {
        var manifest = DbDataKit.Jobs.ManifestGenerator.ForAssembly(
            typeof(DrainJob).Assembly, "sync-e03", new PackageLaunch(LaunchKind.Executable, Command: "dotnet", Args: ["{package}/engine/" + SyncRuntime.Program + ".dll"]));
        return manifest with { Tasks = [.. manifest.Tasks.Where(t => t.Name == "drain").Select(t => t with { Entry = new TaskEntry() })] };
    }

    /// <summary>The checkpoint of a mapping (the item of the mapping and its source's watermark key) as the runner's progress store has it now.</summary>
    public (string Position, DateTimeOffset? Time, long Version)? Watermark(string mapping, string key)
    {
        var checkpoint = new DbDataKit.State.ProgressStore(Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(Database, new DbDataKit.Runner.TaskRef(Package, Channel, "drain"))).GetCheckpoint("watermark", DbDataKit.Sync.State.WatermarkCheckpoint.ItemKey(mapping, key));
        if (checkpoint is null || !checkpoint.Parts.TryGetValue("position", out var position)) return null;
        DateTimeOffset? time = checkpoint.Parts.TryGetValue("position_time", out var at) ? at.AsTime : null;
        return (position.AsText, time, checkpoint.Version);
    }

    /// <summary>Stores a position for a mapping, as a publisher or an administrator would before the first drain (the engine cannot start a replication that has none: its initial load is not on the runner yet).</summary>
    public void SeedWatermark(string mapping, string key, string position)
    {
        var store = new DbDataKit.State.ProgressStore(Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(Database, new DbDataKit.Runner.TaskRef(Package, Channel, "drain")));
        var parts = new Dictionary<string, DbDataKit.State.ProgressValue> { ["position"] = DbDataKit.State.ProgressValue.OfText(position) };
        if (!store.Advance("watermark", parts, expectedVersion: 0, itemKey: DbDataKit.Sync.State.WatermarkCheckpoint.ItemKey(mapping, key), actor: "test"))
            throw new InvalidOperationException($"The checkpoint for '{mapping}' on '{key}' was already there.");
    }

    /// <summary>The checkpoints of the drain's progress in <paramref name="channel"/>: every item and its version, to show that a run of another task left them as they were.</summary>
    public IReadOnlyList<(string Item, string Position, long Version)> DrainCheckpoints(string channel = Channel)
    {
        var store = new DbDataKit.State.ProgressStore(Database, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(Database, new DbDataKit.Runner.TaskRef(Package, channel, "drain")));
        return [.. store.CheckpointNames().SelectMany(name => store.ItemKeys(name).Select(item => store.GetCheckpoint(name, item)!))
            .Select(c => ($"{c.Name}/{c.ItemKey}", string.Join(";", c.Parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={Convert.ToString(p.Value.Value, System.Globalization.CultureInfo.InvariantCulture)}")), c.Version))];
    }

    public StoredRun Run(Guid runId) => Runs.Get(runId) ?? throw new InvalidOperationException($"No run {runId}.");

    public string LogText(Guid runId) => string.Join("\n", Runs.Logs(runId, limit: 10_000).Select(l => $"[{l.Level}] {l.Message}"));

    private static void Rewritable(string directory)
    {
        // a view's directories are read-only (0555): make them writable to delete them
        if (!OperatingSystem.IsWindows())
            foreach (var d in Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories).Prepend(directory))
                File.SetUnixFileMode(d, (UnixFileMode)0b111_111_101);
        Directory.Delete(directory, recursive: true);
    }

    public void Dispose()
    {
        Host.DisposeAsync().AsTask().GetAwaiter().GetResult();
        foreach (var cleanup in Enumerable.Reverse(_cleanups))
        {
            try { cleanup(); }
            catch (Exception) { /* a scratch directory or database left behind is untidy; its name carries a GUID */ }
        }
    }
}

/// <summary>
/// A channel that binds each slot of a set to the definition's own connection of the same name: the grant carries the address the connection's file names and its run login (or its one login), the password
/// taken from the logins the test gives by the variable name of the Sync secret. What a test needs that binds nothing itself.
/// </summary>
internal sealed class DefinitionSlots(IReadOnlyDictionary<string, string> logins) : DbDataKit.Runner.Protocol.Server.ISlotResolver
{
    private readonly List<string> _roots = [];

    public void Add(string configRoot)
    {
        lock (_roots) if (!_roots.Contains(configRoot)) _roots.Add(configRoot);
    }

    public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

    public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
        Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

    public Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct)
    {
        var secrets = DbDataKit.Sync.Core.Secrets.SecretStore.ForProviders();
        string[] roots;
        lock (_roots) roots = [.. _roots];
        var root = roots.LastOrDefault(r => File.Exists(Path.Combine(r, "connections", connection + ".yaml")))
            ?? throw new InvalidOperationException($"No definition of this test has the connection '{connection}' bound to the slot '{slot}'.");
        var defined = DbDataKit.Sync.Core.Config.ConfigRepository.ReadOnly(root, secrets).LoadConnection(connection).ForRole(DbDataKit.Sync.Core.Config.CredentialRole.Run);
        var sql = defined.AuthMode == DbDataKit.Sync.Core.Config.AuthMode.SqlAuth;
        string? password = null;
        if (sql && !logins.TryGetValue(secrets.EnvName(defined.CredentialSecretRef!), out password)
            && !logins.TryGetValue(secrets.EnvName(DbDataKit.Sync.Core.Secrets.SecretRefs.ForConnection(connection)), out password))
            throw new InvalidOperationException($"The test gave no login for the connection '{connection}'.");
        return Task.FromResult(new ConnectionGrant
        {
            Slot = slot, Connection = connection, Role = role, Engine = DbDataKit.Sync.Core.Sql.DriverFailures.EngineFor(defined.DriverType).Value,
            Host = defined.Host, Port = defined.Port, Database = defined.Database, ConnectionString = defined.ConnectionString,
            AuthMode = sql ? "sql" : defined.AuthMode == DbDataKit.Sync.Core.Config.AuthMode.IntegratedAuth ? "integrated" : "none",
            User = sql ? defined.UserId : null, Password = password,
        });
    }
}

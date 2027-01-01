using DbDataKit.Config.Git;
using DbDataKit.Connections;
using DbDataKit.Runner;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Execution;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Packaging;
using DbDataKit.Sync.Drivers.Postgres;
using DbDataKit.Sync.State;
using DbDataKit.Sync.Engine.Runner;
using DbDataKit.Sync.TestSupport;
using LibGit2Sharp;
using Npgsql;
using Xunit;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>
/// The set's trial on PostgreSQL, run by a runner's executor as a published package runs (Design: DbDataRunner/README.md#a-sync-trial-run): the channel <c>test</c> binds the target's slot to a connection whose database is
/// another database of the same server, so the mapping, which names production's database, writes there. Needs a PostgreSQL: <c>DBDATAKIT_TEST_POSTGRES_LOGICAL</c> or <c>DBDATAKIT_TEST_POSTGRES</c>.
/// </summary>
[Trait("Category", "Integration")]
public sealed class TrialOnPostgresTests : IAsyncLifetime
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private readonly NpgsqlConnectionStringBuilder _server = new(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES_LOGICAL") ?? Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES") ?? TestEngines.Postgres.ConnectionString);
    private readonly string _production = $"trial_prod_{Guid.NewGuid():N}";
    private readonly string _test = $"trial_test_{Guid.NewGuid():N}";
    private readonly string _reader = $"trial_reader_{Guid.NewGuid():N}";
    private const string ReaderPassword = "reader-pw-4e1b7a";
    private readonly string _repoRoot = Directory.CreateTempSubdirectory("dbdatasync-trial-pg-").FullName;
    private readonly List<string> _directories = [];

    private string Database(string database) => new NpgsqlConnectionStringBuilder(_server.ConnectionString) { Database = database, Pooling = false }.ConnectionString;

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<long> CountAsync(string database)
    {
        await using var connection = new NpgsqlConnection(Database(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM public.orders_copy", connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    public async ValueTask InitializeAsync()
    {
        Repository.Init(_repoRoot);
        var admin = Database(_server.Database ?? "postgres");
        await ExecuteAsync(admin, $"CREATE DATABASE {_production}");
        await ExecuteAsync(admin, $"CREATE DATABASE {_test}");
        await ExecuteAsync(Database(_production), """
            CREATE TABLE public.orders (id integer PRIMARY KEY, name varchar(50) NOT NULL);
            INSERT INTO public.orders SELECT g, 'order-' || g FROM generate_series(1, 300) g;
            CREATE TABLE public.orders_copy (id integer PRIMARY KEY, name varchar(50) NOT NULL);
            INSERT INTO public.orders_copy VALUES (-1, 'kept in production');
            """);
        await ExecuteAsync(Database(_test), "CREATE TABLE public.orders_copy (id integer PRIMARY KEY, name varchar(50) NOT NULL);");
        await ExecuteAsync(admin, $"CREATE ROLE {_reader} LOGIN PASSWORD '{ReaderPassword}'");
        await ExecuteAsync(Database(_production), $"GRANT SELECT ON public.orders TO {_reader}");

        var config = new ConfigRepository(Path.Combine(_repoRoot, "config"), new GitCommitService(_repoRoot), SecretStore.ForProviders(new InMemorySecretProvider()));
        foreach (var name in new[] { "src-conn", "tgt-conn" })
            config.SaveConnection(new ConnectionInput
            {
                Name = name, DriverType = DriverIds.Postgres, Host = _server.Host, Port = _server.Port, Database = _production, AuthMode = DbDataKit.Sync.Core.Config.AuthMode.SqlAuth,
                UserId = "only-the-channel-knows", Password = "not-the-password", Properties = new Dictionary<string, string> { ["SSL Mode"] = "Disable" },
            }, Author);
        config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = "orders",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic, CronExpression = "0 3 * * *" },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
                Cache = new CacheConfig { Kind = PostgresDriverKinds.CopyStaging },
                Writer = new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
            },
            Endpoints = new TaskEndpoints { Source = new EndpointRef { ConnectionName = "src-conn", Database = _production }, Target = new EndpointRef { ConnectionName = "tgt-conn", Database = _production } },
        }, Author);
        config.SaveTableMapping("orders", new TableMappingConfig
        {
            Name = "main",
            Sources = [new SourceTableSpec { Schema = "public", Table = "orders" }],
            Targets = [new TableSpec { Schema = "public", Table = "orders_copy" }],
            ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "name", TargetColumn = "name" }],
            SourceColumns = [new CachedColumn("id", "integer", false, true, false), new CachedColumn("name", "character varying(50)", false, false, false)],
            TargetColumns = [new CachedColumn("id", "integer", false, true, false), new CachedColumn("name", "character varying(50)", false, false, false)],
        }, Author);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        var admin = Database(_server.Database ?? "postgres");
        foreach (var database in new[] { _production, _test })
        {
            try { await ExecuteAsync(admin, $"DROP DATABASE IF EXISTS {database} WITH (FORCE)"); }
            catch (NpgsqlException) { /* a scratch database left behind carries a GUID in its name */ }
        }

        try { await ExecuteAsync(admin, $"DROP ROLE IF EXISTS {_reader}"); }
        catch (NpgsqlException) { /* a scratch role left behind carries a GUID in its name */ }

        GitTempDirectory.DeleteRecursively(_repoRoot);
        foreach (var directory in _directories)
        {
            try { GitTempDirectory.DeleteRecursively(directory); }
            catch (Exception) { /* untidy, not wrong */ }
        }
    }

    /// <summary>The channel's bindings: <c>crm</c> is production's database, <c>dw-test</c> the test database, both with the server's own login.</summary>
    private sealed class Bindings(NpgsqlConnectionStringBuilder server, string production, string test) : DbDataKit.Runner.Protocol.Server.ISlotResolver
    {
        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());

        public Task<DbDataKit.Jobs.ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct) =>
            Task.FromResult(new DbDataKit.Jobs.ConnectionGrant
            {
                Slot = slot, Connection = connection, Engine = DbDataKit.Dialect.EngineNames.Postgres, Role = role,
                Host = server.Host, Port = server.Port, Database = connection == "dw-test" ? test : production, AuthMode = "sql", User = server.Username, Password = server.Password,
            });
    }

    /// <summary>The Runner's slot resolver over the rig's state database, which exists only once the rig does.</summary>
    private sealed class LaterSlots : DbDataKit.Runner.Protocol.Server.ISlotResolver
    {
        public RunnerSlotResolver? Resolver { get; set; }

        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => Resolver!.Handles(task, slots);

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) =>
            Resolver!.EnvironmentAsync(handles, slots, ct);

        public Task<DbDataKit.Jobs.ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct) => Resolver!.ResolveAsync(slot, connection, role, ct);
    }

    /// <summary>The connections of the Runner: production's <c>crm</c> with a login and a read login that may only SELECT, and <c>dw-test</c>, the test database.</summary>
    private IEnumerable<ConnectionDefinition> Catalog()
    {
        ConnectionDefinition Definition(string name, string database, LoginSpec login, LoginSpec? read = null) => new()
        {
            Name = name,
            Engine = DbDataKit.Dialect.EngineNames.Postgres,
            Address = new AddressSpec { Host = _server.Host!, Port = _server.Port, Database = database },
            Auth = login,
            ReadLogin = read,
        };
        var run = new LoginSpec { Mode = DbDataKit.Connections.AuthMode.Sql, User = _server.Username!, PasswordSecret = "env:SERVER_PW" };
        yield return Definition("crm", _production, run, new LoginSpec { Mode = DbDataKit.Connections.AuthMode.Sql, User = _reader, PasswordSecret = "env:READER_PW" });
        yield return Definition("dw-test", _test, run);
    }

    [Fact]
    public async Task ATrialInTheTestChannel_WritesAtMostItsRowsIntoTheTestDatabase_AndProductionsTargetKeepsItsRows()
    {
        var source = await RunnerPackageSource.CreateAsync(_repoRoot, DriverIds.Postgres);
        _directories.Add(source);
        using var rig = await RunnerRig.StartAsync(DbDataKit.State.StateEngineIds.Sqlite, new Dictionary<string, string>(), new Bindings(_server, _production, _test));
        var drain = await rig.DrainRequestAsync(source, "orders", connectionHandles: new Dictionary<string, string>
        {
            [ConnectionSlots.NameOf("src-conn")] = "crm",
            [ConnectionSlots.NameOf("tgt-conn")] = "dw-test",
        });
        var request = drain with
        {
            Task = new TaskRef(RunnerRig.Package, "test", TrialTasks.Name), RunId = Guid.NewGuid(), Chain = Guid.CreateVersion7().ToString(),
            Inputs = new Dictionary<string, string> { ["replication"] = "orders", ["rows"] = "50", ["mapping"] = "main", ["repo_dir"] = "repo" },
        };

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, $"{result.End.State}: {result.End.Failure?.Message}\n{rig.LogText(result.RunId)}");
        Assert.Equal(50, await CountAsync(_test));
        Assert.Equal(1, await CountAsync(_production));
        Assert.Empty(rig.DrainCheckpoints("test"));
        if (!string.IsNullOrEmpty(_server.Password)) Assert.DoesNotContain(_server.Password, rig.LogText(result.RunId), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ATrialInATestChannelWithNoBindingForItsSource_ReadsProductionsThroughTheReadLogin_AndNeedsNoConfirmation()
    {
        var problems = new List<string>();
        var set = ReplicationSetPackage.Build(_repoRoot, RunnerRig.Package, "2026.11.x", problems);
        Assert.Empty(problems);
        var slots = set!.Manifest.Tasks.Single(t => t.Name == TrialTasks.Name).Connections;
        var source = ConnectionSlots.NameOf("src-conn");
        var target = ConnectionSlots.NameOf("tgt-conn");
        Assert.Equal([(source, SlotAccess.Read), (target, SlotAccess.Write)], slots.Select(s => (s.Name, s.Access)));

        var package = await RunnerPackageSource.CreateAsync(_repoRoot, DriverIds.Postgres);
        _directories.Add(package);
        var later = new LaterSlots();
        using var rig = await RunnerRig.StartAsync(StateEngineIds.Sqlite, new Dictionary<string, string>(), later);
        var publisher = new DefinitionPublisher(rig.Database, RunnerPackages.Kinds(), new PayloadStore(rig.Database), "runner");
        var secrets = new Dictionary<string, string> { ["SERVER_PW"] = _server.Password ?? "", ["READER_PW"] = ReaderPassword };
        var resolver = later.Resolver = new RunnerSlotResolver(publisher, new InMemoryConnectionCatalog(Catalog()),
            new SecretResolverChain([new EnvSecretProvider(n => secrets.GetValueOrDefault(n))]));
        // production binds both; the test channel binds only the target, to a database of its own
        publisher.Bind("prod", DbDataKit.Runner.Staging.PackageActivator.Kind, RunnerRig.Package, source, "crm", "test");
        publisher.Bind("prod", DbDataKit.Runner.Staging.PackageActivator.Kind, RunnerRig.Package, target, "crm", "test");
        publisher.Bind("test", DbDataKit.Runner.Staging.PackageActivator.Kind, RunnerRig.Package, target, "dw-test", "test");

        var task = new TaskRef(RunnerRig.Package, "test", TrialTasks.Name);
        var handles = resolver.Handles(task, slots);       // no production-binding confirmation was written, and none is asked for
        var readLoginOnly = resolver.ReadLoginOnly(task, slots);
        Assert.Equal(new Dictionary<string, string> { [source] = "crm", [target] = "dw-test" }, handles);
        Assert.Equal(new Dictionary<string, string> { [source] = "prod" }, readLoginOnly);
        var warning = RunnerScheduler.ProductionReadWarning(task, readLoginOnly.ToDictionary(p => p.Key, p => (Connection: handles[p.Key], Production: p.Value)));
        Assert.Contains($"the slot '{source}' has no binding in 'test', so it reads the connection 'crm'", warning, StringComparison.Ordinal);

        var drain = await rig.DrainRequestAsync(package, "orders", connectionHandles: handles);
        var request = drain with
        {
            Task = task, RunId = Guid.NewGuid(), Chain = Guid.CreateVersion7().ToString(), ReadLoginOnlySlots = [.. readLoginOnly.Keys],
            Inputs = new Dictionary<string, string> { ["replication"] = "orders", ["rows"] = "50", ["mapping"] = "main", ["repo_dir"] = "repo" },
        };

        var result = await rig.Executor.RunAsync(request);

        Assert.True(result.End.State == TaskEndState.Succeeded && result.ExitCode == 0, $"{result.End.State}: {result.End.Failure?.Message}\\n{rig.LogText(result.RunId)}");
        Assert.Equal(50, await CountAsync(_test));
        Assert.Equal(1, await CountAsync(_production));
        Assert.DoesNotContain(ReaderPassword, rig.LogText(result.RunId), StringComparison.Ordinal);
    }
}

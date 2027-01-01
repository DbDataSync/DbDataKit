using System.Data.Common;
using DbDataKit.DataModel;
using DbDataKit.DataModel.Runner;
using DbDataKit.DataModel.Storage;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Testing;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Protocol;
using DbDataStore.Runtime;
using Microsoft.Data.SqlClient;
using Npgsql;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataStore.Tests;

/// <summary>
/// A store project's seeds on real engines: each version of a model's package carries the model's seeds (<see cref="ModelDeployPackage"/>, <see cref="ModelSeeds.FilesOf"/>), and the model's <c>deploy</c> task (<see cref="ModelDeployJob"/>,
/// run through the DbDataKit.Jobs library's run simulator in this process with this runtime's loader, <see cref="StoreSeeds"/>) creates the model's tables and makes the entity's table hold exactly that version's rows: rows added,
/// changed and removed by key, the version of a changed row raised by one. SQL Server and PostgreSQL, from <c>DBDATAKIT_TEST_SQLSERVER</c> and <c>DBDATAKIT_TEST_POSTGRES</c>.
/// </summary>
public sealed class StoreSeedsDeployTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("store-seeds-deploy-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    public static TheoryData<string> Engines => [EngineNames.SqlServer, EngineNames.Postgres];

    private const string ModelText = """
        schemaVersion: 2
        name: ref
        title: Reference
        storage: {connection: mdm}
        approval: {changes: none}
        entities:
          status:
            title: Status
            key: [code]
            attributes:
              code: {type: VARCHAR(10), required: true}
              label: {type: VARCHAR(100), required: true}
        """;

    private static string ConnectionString(string engine) =>
        Environment.GetEnvironmentVariable(engine == EngineNames.SqlServer ? "DBDATAKIT_TEST_SQLSERVER" : "DBDATAKIT_TEST_POSTGRES") is { Length: > 0 } text
            ? text
            : throw new InvalidOperationException("unreachable");

    private static DbConnection Connection(string engine, string text) => engine == EngineNames.SqlServer ? new SqlConnection(text) : new NpgsqlConnection(text);

    /// <summary>The model's package as the store kind's build writes it, with the project's seeds as they are now; returns its <c>files/</c>, the package's files as a runner lays them out for a task.</summary>
    private string Publish(string version)
    {
        var problems = new List<string>();
        var built = ModelDeployPackage.Build(ModelText, problems);
        Assert.True(built is not null, string.Join("\n", problems));
        var directory = Path.Combine(_root, "packages", version);
        ModelDeployPackage.Write(built! with { Seeds = ModelSeeds.FilesOf(Path.Combine(_root, "project"), "ref") }, directory);
        return Path.Combine(directory, "files");
    }

    private void Seed(string rows)
    {
        var folder = Path.Combine(_root, "project", "seeds", "ref");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "status.yaml"), "columns: [code, label]\nrows:\n" + rows);
    }

    private static async Task<SimulatedAttempt> DeployAsync(string engine, string connectionString, string package, string schema, bool dryRun, bool succeeds = true, string? approvedStatements = null)
    {
        var grant = new ConnectionGrant { Slot = ModelDeploySlots.StorageSlot, Connection = "mdm", Engine = engine };
        SlotOpener slots = (_, _, _) => Task.FromResult<object>(new StorageGrant(grant, async (_, ct) =>
        {
            var c = Connection(engine, connectionString);
            await c.OpenAsync(ct);
            return c;
        }));
        var before = Environment.GetEnvironmentVariable(RunnerProtocolNames.PackageDirectoryVariable);
        Environment.SetEnvironmentVariable(RunnerProtocolNames.PackageDirectoryVariable, package);
        try
        {
            using var simulator = new RunSimulator<ModelDeployJob>(new ModelDeployInput(Schema: schema), slots, package: ModelPackage.NameOf("ref"), channel: "dev", dryRun: dryRun,
                approvedStatements: approvedStatements);
            var attempt = await simulator.RunAsync();
            if (succeeds) Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
            return attempt;
        }
        finally { Environment.SetEnvironmentVariable(RunnerProtocolNames.PackageDirectoryVariable, before); }
    }

    private static async Task<List<string>> RowsAsync(string engine, string connectionString, string schema)
    {
        await using var c = Connection(engine, connectionString);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        var q = engine == EngineNames.SqlServer ? (Func<string, string>)(n => $"[{n}]") : n => $"\"{n}\"";
        cmd.CommandText = $"SELECT {q("code")}, {q("label")}, {q(ModelStorage.VersionColumn)} FROM {q(schema)}.{q("status")} ORDER BY {q("code")}";
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await r.ReadAsync()) rows.Add($"{r.GetString(0)}|{r.GetString(1)}|{Convert.ToInt64(r.GetValue(2), System.Globalization.CultureInfo.InvariantCulture)}");
        return rows;
    }

    private static async Task DropAsync(string engine, string connectionString, string schema)
    {
        await using var c = Connection(engine, connectionString);
        await c.OpenAsync();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = engine == EngineNames.SqlServer
            ? $"DECLARE @sql nvarchar(max) = N''; SELECT @sql = @sql + N'DROP TABLE [{schema}].' + QUOTENAME(name) + N';' FROM sys.tables WHERE schema_id = SCHEMA_ID(N'{schema}'); EXEC sp_executesql @sql; IF SCHEMA_ID(N'{schema}') IS NOT NULL EXEC(N'DROP SCHEMA [{schema}]');"
            : $"DROP SCHEMA IF EXISTS \"{schema}\" CASCADE";
        await cmd.ExecuteNonQueryAsync();
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task Each_version_s_seeds_are_loaded_by_the_deploy_task_and_the_table_matches_that_version(string engine)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(engine == EngineNames.SqlServer ? "DBDATAKIT_TEST_SQLSERVER" : "DBDATAKIT_TEST_POSTGRES")))
            Assert.Skip($"set DBDATAKIT_TEST_{(engine == EngineNames.SqlServer ? "SQLSERVER" : "POSTGRES")} to run on {engine}");
        var connection = ConnectionString(engine);
        // a schema of this run's own (the deploy's input `schema`), so runs in parallel do not meet
        var schema = "ref_" + Guid.NewGuid().ToString("N")[..8];
        ModelSeeds.Loader = new StoreSeeds();
        try
        {
            Seed("  - [open, Open]\n  - [done, Done]\n  - [gone, Gone]\n");
            var v1 = Publish("1");
            Assert.True(File.Exists(Path.Combine(v1, "seeds", "ref", "status.yaml")));

            // a person approved other statements than the ones the deploy would run: it fails and creates nothing
            var other = await DeployAsync(engine, connection, v1, schema, dryRun: false, succeeds: false, approvedStatements: DbDataKit.Runner.RunnerProtocol.StatementsDigest("CREATE TABLE other (id int)"));
            Assert.Equal(RunOutcome.Failed, other.Outcome);
            Assert.Contains("not the ones the person approved", other.Result!.End.Failure!.Message, StringComparison.Ordinal);
            await Assert.ThrowsAnyAsync<DbException>(() => RowsAsync(engine, connection, schema));

            // version 1: the deploy creates the model's tables and loads the seed
            await DeployAsync(engine, connection, v1, schema, dryRun: false);
            Assert.Equal(["done|Done|1", "gone|Gone|1", "open|Open|1"], await RowsAsync(engine, connection, schema));

            // version 2: one row added (new), one changed (done), one removed (gone); a dry run first changes nothing
            Seed("  - [open, Open]\n  - [done, Finished]\n  - [new, New]\n");
            var v2 = Publish("2");
            await DeployAsync(engine, connection, v2, schema, dryRun: true);
            Assert.Equal(["done|Done|1", "gone|Gone|1", "open|Open|1"], await RowsAsync(engine, connection, schema));
            await DeployAsync(engine, connection, v2, schema, dryRun: false);
            Assert.Equal(["done|Finished|2", "new|New|1", "open|Open|1"], await RowsAsync(engine, connection, schema));

            // the same version again changes nothing, and no version moves
            await DeployAsync(engine, connection, v2, schema, dryRun: false);
            Assert.Equal(["done|Finished|2", "new|New|1", "open|Open|1"], await RowsAsync(engine, connection, schema));

            // version 3 empties the seed: the default delete guard refuses it, naming the file, and nothing changes
            File.WriteAllText(Path.Combine(_root, "project", "seeds", "ref", "status.yaml"), "columns: [code, label]\nrows: []\n");
            var v3 = Publish("3");
            var refused = await DeployAsync(engine, connection, v3, schema, dryRun: false, succeeds: false);
            Assert.Equal(RunOutcome.Failed, refused.Outcome);
            Assert.Contains("seeds/ref/status.yaml", refused.Result!.End.Failure!.Message);
            Assert.Equal(["done|Finished|2", "new|New|1", "open|Open|1"], await RowsAsync(engine, connection, schema));

            // version 4 sets the seed's guard to none in seeds/delete-guards.yaml: the package carries it, and the table is emptied (its name follows the deploy's schema)
            File.WriteAllText(Path.Combine(_root, "project", "seeds", "delete-guards.yaml"), "ref.status: {mode: none}\n");
            var v4 = Publish("4");
            Assert.True(File.Exists(Path.Combine(v4, "seeds", "delete-guards.yaml")));
            await DeployAsync(engine, connection, v4, schema, dryRun: false);
            Assert.Empty(await RowsAsync(engine, connection, schema));
        }
        finally
        {
            ModelSeeds.Loader = null;
            await DropAsync(engine, connection, schema);
        }
    }
}

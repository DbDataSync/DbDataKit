using System.Data.Common;
using DbDataKit.Jobs.Api;
using DbDataKit.Runner;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Provisioning;
using DbDataKit.Sync.Drivers.MsSql;
using DbDataKit.Sync.Drivers.Postgres;
using DbDataKit.Sync.Engine.Runner;
using DbDataKit.Sync.TestSupport;
using Microsoft.Data.SqlClient;
using Npgsql;
using Xunit;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>
/// The set's task <c>provision</c> runs only the statements a person approved, on SQL Server and PostgreSQL (Design: docs/publishing.md#runs-of-a-deployed-build): its dry run plans against the live databases with the read login,
/// changes nothing and reports the statements; a run approved for other statements fails before a statement runs and creates nothing; the run approved for the statements the dry run reported creates the table. The check
/// a run makes is the runner job's (<c>RunnerJob.RequireApprovedStatements</c>): the digest the runner put among the run's inputs against the digest of the statements the task is about to run.
/// Needs the engines of <c>testenv.sh env dbdatakit</c> (<c>DBDATAKIT_TEST_SQLSERVER</c>, <c>DBDATAKIT_TEST_POSTGRES</c>), or <c>DBDATAKIT_TEST_MSSQL</c> and the PostgreSQL of <c>testenv.sh env dbdatasync</c>.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ProvisionApprovalConformanceTests : IAsyncLifetime
{
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-provision-").FullName;
    private readonly List<Func<Task>> _cleanups = [];

    private static string SqlServer => Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SQLSERVER") ?? TestEngines.MsSql.ConnectionString;

    private static string Postgres => Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES") ?? TestEngines.Postgres.ConnectionString;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        NpgsqlConnection.ClearAllPools();
        foreach (var cleanup in Enumerable.Reverse(_cleanups))
        {
            try { await cleanup(); }
            catch (DbException) { /* a scratch object left behind carries a GUID in its name */ }
        }
        GitTempDirectory.DeleteRecursively(_root);
    }

    private static async Task ExecAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 300;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<bool> ExistsAsync(DbConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) > 0;
    }

    private void Write(string relative, string text)
    {
        var path = Path.Combine(_root, "config", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>A replication <c>orders</c> from <paramref name="source"/> to <paramref name="target"/> with one mapping <c>main</c> of the columns id and name into a table the target does not have.</summary>
    private void Definition(string engine, string host, int port, string user, string source, string sourceDatabase, string sourceSchema, string target, string targetDatabase, string targetSchema)
    {
        foreach (var (name, database) in new[] { (source, sourceDatabase), (target, targetDatabase) })
            Write($"connections/{name}.yaml", $"""
                schema: connection/2
                name: {name}
                engine: {engine}
                address:
                  host: {host}
                  port: {port}
                  database: {database}
                auth:
                  mode: sql
                  user: {user}
                  password_secret: secret:dbdatakit:sync:connection:{name}

                """);
        Write("replications/orders/task.yaml", $"""
            schemaVersion: 2
            name: orders
            scheduling:
              mode: Periodic
              cronExpression: 0 3 * * *
            changeProcessing:
              reader:
                kind: BatchReload
              cache:
                kind: StagingTable
              writer:
                kind: DeleteInsert
            endpoints:
              source:
                connectionName: {source}
                database: {sourceDatabase}
              target:
                connectionName: {target}
                database: {targetDatabase}

            """);
        Write("replications/orders/table-mappings/main.yaml", $"""
            schemaVersion: 1
            name: main
            sources:
            - schema: {sourceSchema}
              table: orders
            targets:
            - schema: {targetSchema}
              table: orders_copy
            columnMappings:
            - sourceColumn: id
              targetColumn: id
            - sourceColumn: name
              targetColumn: name

            """);
    }

    /// <summary>The check a run on a runner makes: the statements it is about to run must have the digest the person's approval carries, or it stops with nothing changed.</summary>
    private static Action<string> ApprovedFor(string statements) => about =>
    {
        if (!string.Equals(RunnerProtocol.StatementsDigest(statements), RunnerProtocol.StatementsDigest(about), StringComparison.Ordinal))
            throw new TaskFailureException(TaskFailureKind.Permanent, "The statements this run would make are not the ones the person approved.");
    };

    private static readonly ProvisionInput Create = new("orders", "main", ProvisioningActions.CreateTargetTable);

    /// <summary>The dry run, a run approved for other statements, and the approved run, on the definition in <c>config/</c> with <paramref name="logins"/>; <paramref name="exists"/> says whether the target table is there.</summary>
    private async Task DryRunThenApproveAsync(IReadOnlyDictionary<string, (string ConnectionString, IDriver Driver)> logins, Func<Task<bool>> exists)
    {
        var config = ConfigRepository.ReadOnly(Path.Combine(_root, "config"), SecretStore.ForProviders());
        var drivers = new DriverRegistry();
        foreach (var driver in logins.Values.Select(l => l.Driver).DistinctBy(d => d.DriverType)) drivers.Register(driver);
        var connections = new Logins(logins);
        var provisioner = new MappingProvisioner(config, connections, new NothingAfterApply(), new MappingColumnReader(new Catalog(connections)), drivers);

        // the dry run reads the statements with the read login and changes nothing
        var dry = await ProvisionRun.RunAsync(provisioner, Create, dryRun: true, _ => Assert.Fail("a dry run checks no approval"), CancellationToken.None);
        var planned = Assert.IsType<ProvisionStatementsReport>(dry.Planned);
        Assert.Null(dry.Applied);
        var statement = Assert.Single(planned.Statements);
        Assert.Contains("CREATE TABLE", statement.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("orders_copy", statement.Text, StringComparison.Ordinal);
        Assert.Equal(statement.Text, planned.StatementText);
        Assert.Equal(new[] { CredentialRole.Read }, connections.Roles.Distinct());
        Assert.False(await exists());

        // a run approved for other statements stops before one runs: the table is not created
        var refused = await Assert.ThrowsAsync<TaskFailureException>(() =>
            ProvisionRun.RunAsync(provisioner, Create, dryRun: false, ApprovedFor("CREATE TABLE something_else (id int)"), CancellationToken.None));
        Assert.Equal(TaskFailureKind.Permanent, refused.Kind);
        Assert.False(await exists());

        // the run approved for the statements the dry run reported creates the table
        var applied = await ProvisionRun.RunAsync(provisioner, Create, dryRun: false, ApprovedFor(planned.StatementText), CancellationToken.None);
        var report = Assert.IsType<ProvisionReport>(applied.Applied);
        Assert.True(report.Steps.Count == 1 && report.Steps.All(s => s.Succeeded), string.Join("; ", report.Steps.Select(s => $"{s.Title}: {s.Error}")));
        Assert.True(await exists());

        // planned again, nothing is left to approve
        var again = await ProvisionRun.RunAsync(provisioner, Create, dryRun: true, _ => Assert.Fail("a dry run checks no approval"), CancellationToken.None);
        Assert.Empty(again.Planned!.Statements);
        Assert.Equal("", again.Planned.StatementText);
    }

    [Fact]
    public async Task OnSqlServer_ADryRunOfProvisionChangesNothing_ARunApprovedForOtherStatementsCreatesNothing_AndTheApprovedRunCreatesTheTable()
    {
        var builder = new SqlConnectionStringBuilder(SqlServer);
        var (host, port) = (builder.DataSource.Split(',')[0], int.Parse(builder.DataSource.Split(',')[1], System.Globalization.CultureInfo.InvariantCulture));
        var source = $"PvSrc_{_suffix}";
        var target = $"PvTgt_{_suffix}";
        await using (var server = new SqlConnection(SqlServer))
        {
            await server.OpenAsync();
            await ExecAsync(server, $"CREATE DATABASE [{source}]; CREATE DATABASE [{target}];");
        }
        _cleanups.Add(async () =>
        {
            SqlConnection.ClearAllPools();
            await using var server = new SqlConnection(SqlServer);
            await server.OpenAsync();
            await MsSqlScratch.DropDatabaseAsync(server, source);
            await MsSqlScratch.DropDatabaseAsync(server, target);
        });
        var sourceAdmin = new SqlConnectionStringBuilder(SqlServer) { InitialCatalog = source }.ConnectionString;
        var targetAdmin = new SqlConnectionStringBuilder(SqlServer) { InitialCatalog = target }.ConnectionString;
        await using (var db = new SqlConnection(sourceAdmin))
        {
            await db.OpenAsync();
            await ExecAsync(db, "CREATE TABLE dbo.orders (id INT NOT NULL PRIMARY KEY, name NVARCHAR(50) NOT NULL); INSERT INTO dbo.orders VALUES (1, N'a');");
        }

        Definition(EngineNames.SqlServer, host, port, builder.UserID, "src", source, "dbo", "tgt", target, "dbo");
        async Task<bool> Exists()
        {
            await using var db = new SqlConnection(targetAdmin);
            await db.OpenAsync();
            return await ExistsAsync(db, "SELECT COUNT(*) FROM sys.tables WHERE name = 'orders_copy'");
        }

        await DryRunThenApproveAsync(new Dictionary<string, (string, IDriver)> { ["src"] = (sourceAdmin, new MsSqlDriver()), ["tgt"] = (targetAdmin, new MsSqlDriver()) }, Exists);
    }

    [Fact]
    public async Task OnPostgres_ADryRunOfProvisionChangesNothing_ARunApprovedForOtherStatementsCreatesNothing_AndTheApprovedRunCreatesTheTable()
    {
        var builder = new NpgsqlConnectionStringBuilder(Postgres);
        var database = $"pv_{_suffix}";
        await using (var server = new NpgsqlConnection(Postgres))
        {
            await server.OpenAsync();
            await ExecAsync(server, $"CREATE DATABASE {database}");
        }
        _cleanups.Add(async () =>
        {
            NpgsqlConnection.ClearAllPools();
            await using var server = new NpgsqlConnection(Postgres);
            await server.OpenAsync();
            await ExecAsync(server, $"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
        });
        var admin = new NpgsqlConnectionStringBuilder(Postgres) { Database = database }.ConnectionString;
        await using (var db = new NpgsqlConnection(admin))
        {
            await db.OpenAsync();
            await ExecAsync(db, "CREATE TABLE public.orders (id integer PRIMARY KEY, name varchar(50) NOT NULL); INSERT INTO public.orders VALUES (1, 'a');");
        }

        Definition(EngineNames.Postgres, builder.Host!, builder.Port, builder.Username!, "src", database, "public", "tgt", database, "public");
        async Task<bool> Exists()
        {
            await using var db = new NpgsqlConnection(admin);
            await db.OpenAsync();
            return await ExistsAsync(db, "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'orders_copy'");
        }

        await DryRunThenApproveAsync(new Dictionary<string, (string, IDriver)> { ["src"] = (admin, new PostgresDriver()), ["tgt"] = (admin, new PostgresDriver()) }, Exists);
    }

    /// <summary>Opens each connection with the connection string the test gives it, and keeps the role each open asked for.</summary>
    private sealed class Logins(IReadOnlyDictionary<string, (string ConnectionString, IDriver Driver)> logins) : IConnectionFactory
    {
        public List<CredentialRole> Roles { get; } = [];

        public async Task<(DbConnection Connection, IDriver Driver)> OpenAsync(string connectionName, CredentialRole role, CancellationToken cancellationToken)
        {
            lock (Roles) Roles.Add(role);
            var (text, driver) = logins[connectionName];
            DbConnection connection = driver is PostgresDriver ? new NpgsqlConnection(text) : new SqlConnection(text);
            await connection.OpenAsync(cancellationToken);
            return (connection, driver);
        }
    }

    private sealed class Catalog(IConnectionFactory connections) : IColumnCatalog
    {
        public async Task<IReadOnlyList<ColumnMetadata>> ListColumnsAsync(string connectionName, string database, string schema, string table, CancellationToken cancellationToken)
        {
            var (connection, driver) = await connections.OpenAsync(connectionName, CredentialRole.Read, cancellationToken);
            await using (connection) return await driver.ListColumnsAsync(connection, database, schema, table, cancellationToken);
        }
    }
}

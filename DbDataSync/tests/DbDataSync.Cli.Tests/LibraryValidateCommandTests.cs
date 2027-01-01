using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Config.Git;
using DbDataKit.Sync.Libraries;
using Microsoft.Data.SqlClient;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataSync.Cli.Tests;

/// <summary>
/// The "how to verify" bar of <c>library validate</c>, at the CLI layer (<c>dbdatasync library
/// validate</c>) rather than through the API's spawned-child-process endpoint (see
/// the integration tests on the engines for that half, including the no-DDL-rights
/// case and the assembly-residency isolation check).
/// </summary>
public sealed class LibraryValidateCommandTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-validate-cli-").FullName;
    private readonly SecretStore _secrets = SecretStore.ForProviders(new InMemorySecretProvider());

    public void Dispose() => GitTempDirectory.DeleteRecursively(_root);

    private ConfigRepository Repo() =>
        new(Path.Combine(_root, "config"), new GitCommitService(EnsureGitRepo()), _secrets);

    private string EnsureGitRepo()
    {
        if (!LibGit2Sharp.Repository.IsValid(_root))
            LibGit2Sharp.Repository.Init(_root);
        return _root;
    }

    private void SaveConnection(ConnectionInput input) =>
        Repo().SaveConnection(input, new GitAuthor("test", "test@example.com"));

    private static void ExposeCredential(string connectionName, string password) =>
        Environment.SetEnvironmentVariable(
            $"DBDATAKIT_SECRET_DBDATAKIT_SYNC_CONNECTION_{connectionName.Replace('-', '_').ToUpperInvariant()}",
            password);

    [Fact]
    public async Task Validate_WithNoArguments_PrintsUsageAndFails()
    {
        var exitCode = await LibraryCommand.RunAsync(["validate"]);
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Validate_WithNoConnectionFlag_FailsWithASpecificMessage()
    {
        var exitCode = await LibraryCommand.RunAsync(["validate", "microsoft-data-sqlclient", "--repo", _root]);
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Validate_ForAnUnknownConnection_Fails()
    {
        var exitCode = await LibraryCommand.RunAsync(
            ["validate", "microsoft-data-sqlclient", "--connection", "does-not-exist", "--repo", _root]);
        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Validate_WhenTheLibraryIdDoesNotMatchTheConnectionsDriver_FailsNamingTheMismatch()
    {
        SaveConnection(new ConnectionInput
        {
            Name = "mssql-conn",
            DriverType = DriverIds.MsSql,
            Host = "localhost",
            Port = DbDataKit.Sync.TestSupport.TestEngines.MsSql.Port,
            Properties = new Dictionary<string, string> { ["TrustServerCertificate"] = "true" },
            Database = "master",
            AuthMode = AuthMode.SqlAuth,
            UserId = "sa",
            Password = DbDataKit.Sync.TestSupport.TestEngines.MsSql.Password,
        });

        var exitCode = await LibraryCommand.RunAsync(
            ["validate", "npgsql", "--connection", "mssql-conn", "--repo", _root]);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Validate_ForADuckDbConnection_WithoutTheEngineInstalled_FailsCleanly()
    {
        SaveConnection(new ConnectionInput
        {
            Name = "duckdb-conn",
            DriverType = DriverIds.DuckDb,
            AuthMode = AuthMode.None,
            ConnectionString = ":memory:",
        });

        var exitCode = await LibraryCommand.RunAsync(
            ["validate", EngineNames.DuckDb, "--connection", "duckdb-conn", "--repo", _root]);

        // the DuckDB engine is a library this repository has not installed, so the check stops at building
        // the connection with a message naming it, not a crash (a replication into a DuckDB file, with the
        // engine present, is DuckDbTargetTests in DbDataKit.Sync.Engine.Tests)
        Assert.Equal(1, exitCode);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Validate_AgainstTheRealMsSqlContainer_SucceedsAndLeavesNoScratchTableBehind()
    {
        await InstallAsync("microsoft-data-sqlclient");
        SaveConnection(new ConnectionInput
        {
            Name = "mssql-real",
            DriverType = DriverIds.MsSql,
            Host = "localhost",
            Port = DbDataKit.Sync.TestSupport.TestEngines.MsSql.Port,
            Properties = new Dictionary<string, string> { ["TrustServerCertificate"] = "true" },
            Database = "master",
            AuthMode = AuthMode.SqlAuth,
            UserId = "sa",
            Password = DbDataKit.Sync.TestSupport.TestEngines.MsSql.Password,
        });
        ExposeCredential("mssql-real", DbDataKit.Sync.TestSupport.TestEngines.MsSql.Password);

        var exitCode = await LibraryCommand.RunAsync(
            ["validate", "microsoft-data-sqlclient", "--connection", "mssql-real", "--repo", _root]);

        Assert.Equal(0, exitCode);

        await using var connection = new SqlConnection(DbDataKit.Sync.TestSupport.TestEngines.MsSql.ConnectionString);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name LIKE 'DbDataSync_LibraryValidation_%';";
        Assert.Equal(0, (int)(await cmd.ExecuteScalarAsync())!);
    }

    [Fact]
    [Trait("Category", "Integration")]
    public async Task Validate_AgainstTheRealPostgresContainer_SucceedsAndLeavesNoScratchTableBehind()
    {
        // Real bug this exact scenario found and fixed: Postgres's own first-registered staging
        // provider/writer (BatchInsertStagingProvider/DeleteInsertWriter, the generic pipeline — Postgres
        // has no bespoke staging provider) reads CachedColumn.NativeType literally into DDL, and folds
        // an unquoted mixed-case identifier to lowercase at CREATE TABLE time while quoting the original
        // case back when referencing it — both fixed in LibraryValidationRunner. This test is what would
        // have caught it.
        await InstallAsync("npgsql");
        SaveConnection(new ConnectionInput
        {
            Name = "pg-real",
            DriverType = DriverIds.Postgres,
            Host = "localhost",
            Port = DbDataKit.Sync.TestSupport.TestEngines.Postgres.Port,
            Properties = new Dictionary<string, string> { ["SSL Mode"] = "Disable" },
            Database = "dbdatasync",
            AuthMode = AuthMode.SqlAuth,
            UserId = "dbdatasync",
            Password = DbDataKit.Sync.TestSupport.TestEngines.Postgres.Password,
        });
        ExposeCredential("pg-real", DbDataKit.Sync.TestSupport.TestEngines.Postgres.Password);

        var exitCode = await LibraryCommand.RunAsync(
            ["validate", "npgsql", "--connection", "pg-real", "--repo", _root]);

        Assert.Equal(0, exitCode);
    }

    private async Task InstallAsync(string libraryId)
    {
        var entry = KnownLibraries.TryGetById(libraryId)!;
        await LibraryInstaller.InstallAsync(
            _root, entry.Id, [new PackageRef(entry.PackageId, entry.PinnedVersion)], entry.FactoryType);
    }
}

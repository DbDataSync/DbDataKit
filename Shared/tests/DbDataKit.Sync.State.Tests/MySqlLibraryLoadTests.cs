using System.Data.Common;
using DbDataKit.Sync.Libraries;

namespace DbDataKit.Sync.State.Tests;

/// <summary>
/// A library installed into a repository's <c>libraries/</c> folder opens a real MySQL connection through <see cref="LibraryRegistry"/> with no
/// compile-time reference in Sync: <c>DbDataKit.Sync.Drivers.MySql.csproj</c> compiles against <c>MySqlConnector</c>'s typed API with
/// <c>ExcludeAssets="runtime"</c>, so the assembly is not shipped and is loaded at first touch through the installed library
/// (<see cref="DbDataKit.Sync.Packaging.BuiltInDriverLibraries"/>). The library's own tests are <c>Shared/tests/DbDataKit.Sync.Libraries.Tests</c>;
/// these need the MySQL engine (<c>DBDATAKIT_TEST_MYSQL</c>) and NuGet.
/// </summary>
[Trait("Category", "Integration")]
public sealed class MySqlLibraryLoadTests : IAsyncLifetime
{
    private readonly string _repoRoot = Path.Combine(Path.GetTempPath(), $"dbdatasync-library-test-{Guid.NewGuid():N}");

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_repoRoot);
        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        try { Directory.Delete(_repoRoot, recursive: true); } catch (IOException) { /* best effort */ }
        return ValueTask.CompletedTask;
    }

    [Fact]
    public void MySqlConnector_IsReferencedOnlyByItsOwnBuiltInDriver_WithRuntimeAssetsExcluded()
    {
        // Sync's projects: DbDataSync/ and the DbDataKit.Sync.* libraries and tests under Shared/
        var repoRoot = FindRepoRoot();
        var folders = new[] { Path.Combine(repoRoot, "DbDataSync") }
            .Concat(new[] { "src", "tests" }.SelectMany(kind =>
                Directory.EnumerateDirectories(Path.Combine(repoRoot, "Shared", kind), "DbDataKit.Sync.*")));
        var csprojFiles = folders.SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

        // A real <PackageReference Include="MySqlConnector" ...>, not a bare substring — MySqlConnector
        // is this whole test suite's own canary example of "restored, only ever compiled against by its
        // one built-in driver (and that driver's own test project)",
        // so a comment explaining that pattern elsewhere is expected to name it too, the same way
        // DbDataKit.Sync.State.Tests.csproj's own comment on LibraryInstallFixture does.
        //
        // The legitimate references, the same split every other built-in driver's package has
        // (e.g. Microsoft.Data.SqlClient in DbDataKit.Sync.Drivers.MsSql.csproj vs. another test project):
        // the driver itself, and the hosts that run it (the shared composer is compiled against the driver's
        // types), all ExcludeAssets="runtime" so the assembly still isn't physically shipped by them
        // (loadable only through an installed library's armed resolver — BuiltInDriverLibraries); and that driver's own test project, which needs the real runtime assembly directly to
        // exercise it and carries no such exclusion; and the runner tests' project, which opens MySQL and MariaDB
        // connections itself to set up and compare the tables of ChangeApplyReplicationTests, the same
        // way it already does for SQL Server and PostgreSQL.
        var referencingProjects = new List<string>();
        foreach (var path in csprojFiles)
        {
            var content = File.ReadAllText(path);
            if (!content.Contains("Include=\"MySqlConnector\"", StringComparison.Ordinal))
                continue;

            var fileName = Path.GetFileName(path);
            referencingProjects.Add(fileName);

            if (fileName is not ("DbDataKit.Sync.Drivers.MySql.Tests.csproj" or "DbDataKit.Sync.Engine.Tests.csproj"))
                Assert.Contains("ExcludeAssets=\"runtime\"", content, StringComparison.Ordinal);
        }

        Assert.Equal(
            new HashSet<string>
            {
                "DbDataKit.Sync.Drivers.MySql.csproj", "DbDataKit.Sync.Drivers.MySql.Tests.csproj",
                "DbDataKit.Sync.Engine.csproj", "DbDataSync.TaskRunner.csproj", "DbDataSync.Cli.csproj",
                "DbDataKit.Sync.Engine.Tests.csproj",
            },
            referencingProjects.ToHashSet());
    }

    [Fact]
    public async Task GetFactory_OpensARealConnectionToMySql_WithNoCompileTimeReference()
    {
        await LibraryInstaller.InstallAsync(
            _repoRoot, "MySqlConnector", [new PackageRef("MySqlConnector", "2.4.0")],
            "MySqlConnector.MySqlConnectorFactory, MySqlConnector");

        var registry = new LibraryRegistry(_repoRoot).LoadAll();
        Assert.Contains("MySqlConnector", registry.Installed.Keys);

        var factory = registry.GetFactory("MySqlConnector");
        await using DbConnection connection = factory.CreateConnection()!;
        connection.ConnectionString =
            TestSupport.TestEngines.MySql.ConnectionString;
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = "SELECT 1;";
        var result = await command.ExecuteScalarAsync();

        Assert.Equal(1L, Convert.ToInt64(result));
    }

    /// <summary>
    /// Reflection-assist, at the layer that owns it: <see cref="LibraryInstaller"/>
    /// itself never consults <see cref="KnownLibraries"/> — only its callers (the CLI, the API) do — so
    /// calling it directly with <c>factoryType: null</c> is exactly "MySqlConnector, as if it were not in
    /// the catalog". Reflection-assist finds it, and the resulting factory really opens the container.
    /// </summary>
    [Fact]
    public async Task Install_WithoutAFactoryType_DiscoversItByReflection_AndTheFactoryResolves()
    {
        var manifest = await LibraryInstaller.InstallAsync(
            _repoRoot, "MySqlConnector", [new PackageRef("MySqlConnector", "2.4.0")], factoryType: null);

        Assert.Equal("MySqlConnector.MySqlConnectorFactory, MySqlConnector", manifest.FactoryType);

        var registry = new LibraryRegistry(_repoRoot).LoadAll();
        var factory = registry.GetFactory("MySqlConnector");
        await using DbConnection connection = factory.CreateConnection()!;
        connection.ConnectionString =
            TestSupport.TestEngines.MySql.ConnectionString;
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = "SELECT 1;";
        var result = await command.ExecuteScalarAsync();

        Assert.Equal(1L, Convert.ToInt64(result));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "DbDataKit.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find the repository root (DbDataKit.slnx).");
    }
}

using System.Data.Common;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Sync.Libraries.Tests;

/// <summary>
/// A library is installed from NuGet into a repository's <c>libraries/</c> folder, and <see cref="LibraryRegistry"/> loads it and hands out its
/// <see cref="DbProviderFactory"/> with no compile-time reference to the package; a lookup that misses names the install to run. The tests that
/// open a real MySQL connection through such a library are Sync's (<c>DbDataSync.State.Tests</c>, <c>MySqlLibraryLoadTests</c>), where the engine runs.
/// Needs network access to NuGet and to the DuckDB release.
/// </summary>
public sealed class LibraryLoadTests
{
    private readonly string _repoRoot = BoundLibraryFolders.Create("library-load");

    [Fact]
    public async Task Install_RestoresTheClosure_AndWritesTheManifest()
    {
        var manifest = await LibraryInstaller.InstallAsync(
            _repoRoot, "MySqlConnector", [new PackageRef("MySqlConnector", "2.4.0")],
            "MySqlConnector.MySqlConnectorFactory, MySqlConnector");

        Assert.Equal("MySqlConnector", manifest.Id);
        var libraryDir = LibraryPaths.LibraryDir(_repoRoot, "MySqlConnector");
        Assert.True(File.Exists(LibraryPaths.ManifestPath(libraryDir)));

        var libDir = LibraryPaths.LibDir(libraryDir);
        var dlls = Directory.EnumerateFiles(libDir, "*.dll", SearchOption.AllDirectories).Select(Path.GetFileName).ToList();
        Assert.Contains("MySqlConnector.dll", dlls);
        Assert.True(File.Exists(LibraryResolution.LockPath(libraryDir)));
        Assert.Contains("mysqlconnector/2.4.0", File.ReadAllText(LibraryResolution.LockPath(libraryDir)));
    }

    /// <summary>
    /// The `duckdb` catalog entry is the bare DuckDB.NET.Data package; the engine (DuckDB 2.0.0) is added from
    /// the repository's pin, downloaded and hash-checked. Needs network access to NuGet and to the DuckDB release.
    /// </summary>
    [Fact]
    public async Task GetFactory_OpensDuckDb_FromTheInstalledPackageAndThePinnedEngine()
    {
        var entry = KnownLibraries.TryGetById(EngineNames.DuckDb)!;
        await LibraryInstaller.InstallAsync(
            _repoRoot, entry.Id, [new PackageRef(entry.PackageId, entry.PinnedVersion)], entry.FactoryType);

        var libDir = LibraryPaths.LibDir(LibraryPaths.LibraryDir(_repoRoot, EngineNames.DuckDb));
        Assert.Contains(Directory.EnumerateFiles(libDir).Select(Path.GetFileName), n => n is "libduckdb.so" or "libduckdb.dylib" or "duckdb.dll");

        var registry = new LibraryRegistry(_repoRoot).LoadAll();
        var factory = registry.GetFactory(EngineNames.DuckDb);
        await using DbConnection connection = factory.CreateConnection()!;
        connection.ConnectionString = "Data Source=:memory:";
        await connection.OpenAsync();

        var command = connection.CreateCommand();
        command.CommandText = "SELECT version();";
        Assert.Equal("v" + DuckDbEngine.PinnedVersion, (string?)await command.ExecuteScalarAsync());
    }



    /// <summary>A real, restorable package with no <see cref="DbProviderFactory"/> subclass at all —
    /// proves the "zero matches" branch of reflection-assist ends in the same clear failure a caller
    /// gets today, and that nothing is left half-installed on disk afterward.</summary>
    [Fact]
    public async Task Install_WithoutAFactoryType_WhenNothingIsFound_FailsAndLeavesNothingInstalled()
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => LibraryInstaller.InstallAsync(
            _repoRoot, "Newtonsoft.Json", [new PackageRef("Newtonsoft.Json", "13.0.3")], factoryType: null));

        Assert.Contains("DbProviderFactory", ex.Message);
        Assert.False(Directory.Exists(LibraryPaths.LibraryDir(_repoRoot, "Newtonsoft.Json")));
    }

    [Fact]
    public void GetFactory_ForAnUninstalledLibrary_NamesTheInstallCommand()
    {
        var registry = new LibraryRegistry(_repoRoot).LoadAll();

        var ex = Assert.Throws<InvalidOperationException>(() => registry.GetFactory("NotInstalled"));

        Assert.Contains("dbdatasync library install", ex.Message);
    }

    /// <summary>
    /// The scenario `follow-up-library-install-paths-disagree-on-the-resulting-library-id.md` documented:
    /// installed via `POST /api/libraries` (keyed by package id, <c>"MySqlConnector"</c>), then looked up
    /// by the catalog id (<c>"mysql-connector"</c>) a driver.yaml's <c>library:</c> field or
    /// <c>from-catalog</c> would use instead. Names the installed id directly as a "did you mean" — not
    /// the generic "not installed".
    /// </summary>
    [Fact]
    public async Task GetFactory_ForACatalogId_WhenOnlyThePackageIdIsInstalled_NamesTheInstalledPackageId()
    {
        await LibraryInstaller.InstallAsync(
            _repoRoot, "MySqlConnector", [new PackageRef("MySqlConnector", "2.4.0")],
            "MySqlConnector.MySqlConnectorFactory, MySqlConnector");
        var registry = new LibraryRegistry(_repoRoot).LoadAll();

        var ex = Assert.Throws<InvalidOperationException>(() => registry.GetFactory("mysql-connector"));

        Assert.Contains("under the package id 'MySqlConnector'", ex.Message);
        Assert.Contains("Did you mean 'MySqlConnector'", ex.Message);
    }

    /// <summary>The reverse direction: installed via the catalog id (<c>POST /api/drivers/from-catalog</c>'s
    /// own shape), looked up by the raw package id instead.</summary>
    [Fact]
    public async Task GetFactory_ForAPackageId_WhenOnlyTheCatalogIdIsInstalled_NamesTheInstalledCatalogId()
    {
        await LibraryInstaller.InstallAsync(
            _repoRoot, "mysql-connector", [new PackageRef("MySqlConnector", "2.4.0")],
            "MySqlConnector.MySqlConnectorFactory, MySqlConnector");
        var registry = new LibraryRegistry(_repoRoot).LoadAll();

        var ex = Assert.Throws<InvalidOperationException>(() => registry.GetFactory("MySqlConnector"));

        Assert.Contains("under the catalog id 'mysql-connector'", ex.Message);
        Assert.Contains("Did you mean 'mysql-connector'", ex.Message);
    }

    /// <summary>An id nobody's installed under either shape still gets the plain, original message — the
    /// alias hint only fires when there is a real alias to name.</summary>
    [Fact]
    public async Task GetFactory_ForACatalogId_WhenNeitherShapeIsInstalled_NamesTheInstallCommand_NotAPhantomAlias()
    {
        await LibraryInstaller.InstallAsync(
            _repoRoot, "Npgsql", [new PackageRef("Npgsql", "9.0.3")],
            "Npgsql.NpgsqlFactory, Npgsql");
        var registry = new LibraryRegistry(_repoRoot).LoadAll();

        var ex = Assert.Throws<InvalidOperationException>(() => registry.GetFactory("mysql-connector"));

        Assert.Contains("dbdatasync library install mysql-connector", ex.Message);
    }
}

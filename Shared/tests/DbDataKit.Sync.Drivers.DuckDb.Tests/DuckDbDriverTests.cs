using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.DuckDb;
using DbDataKit.Sync.Drivers.Generic;

namespace DbDataKit.Sync.Drivers.DuckDb.Tests;

public sealed class DuckDbDriverTests
{
    private static ConnectionConfig Config(string? connectionString = null) => new()
    {
        Name = "duck",
        DriverType = DriverIds.DuckDb,
        AuthMode = AuthMode.None,
        ConnectionString = connectionString,
    };

    /// <summary>
    /// Empty, and meant — a query-first source reads what its scanners reach, not the catalog of the
    /// database the query runs in. Asserted so that "returns nothing" stays a stated answer rather
    /// than decaying into "throws once somebody browses it".
    /// </summary>
    [Fact]
    public async Task Introspection_ReturnsEmptyListsWithoutThrowing()
    {
        var driver = new DuckDbDriver();
        await using var connection = driver.CreateConnection(Config(), null);
        await connection.OpenAsync();

        Assert.Empty(await driver.ListDatabasesAsync(connection, CancellationToken.None));
        Assert.Empty(await driver.ListTablesAsync(connection, "main", CancellationToken.None));
        Assert.Empty(await driver.ListColumnsAsync(connection, "main", "main", "t", CancellationToken.None));
    }

    /// <summary>Even with real tables in front of it. The lists are empty because the driver says so,
    /// not because the database happened to be.</summary>
    [Fact]
    public async Task Introspection_StaysEmptyEvenWhenTheDatabaseHasTables()
    {
        var driver = new DuckDbDriver();
        await using var connection = driver.CreateConnection(Config(), null);
        await connection.OpenAsync();

        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE t (Id INTEGER)";
        await cmd.ExecuteNonQueryAsync();

        Assert.Empty(await driver.ListTablesAsync(connection, "main", CancellationToken.None));
    }

    /// <summary>
    /// A bare path is what every DuckDB example takes and therefore what an operator types;
    /// <c>DuckDBConnection</c> takes ADO.NET syntax and throws on one. The driver reads the obvious
    /// meaning rather than bouncing back a syntax error about a syntax nobody mentioned.
    /// <para>
    /// The expected values use the key spelling the builder emits (<c>DataSource</c>; DuckDB.NET 1.5.5 wrote <c>data source</c>) because every form goes out through
    /// <c>DuckDBConnectionStringBuilder</c>, which canonicalizes the key — including the one built
    /// from the <c>InMemory</c> default, so there is one output shape rather than two that differ by
    /// which branch produced them.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData(null, "DataSource=:memory:")]
    [InlineData("", "DataSource=:memory:")]
    [InlineData(":memory:", "DataSource=:memory:")]
    [InlineData("/var/lib/warehouse.duckdb", "DataSource=/var/lib/warehouse.duckdb")]
    [InlineData("Data Source=/var/lib/warehouse.duckdb", "DataSource=/var/lib/warehouse.duckdb")]
    public void ConnectionString_NormalizesABarePathAndDefaultsToInMemory(string? configured, string expected)
    {
        Assert.Equal(expected, DuckDbDriver.BuildConnectionString(Config(configured)));
    }

    [Fact]
    public void ConnectionString_CarriesTheFreeFormPropertiesBag()
    {
        var config = Config(":memory:");
        config.Properties["access_mode"] = "READ_ONLY";

        Assert.Contains("access_mode=READ_ONLY", DuckDbDriver.BuildConnectionString(config));
    }

    [Fact]
    public async Task TestAsync_ReportsTheEngineVersion()
    {
        var driver = new DuckDbDriver();
        await using var connection = driver.CreateConnection(Config(), null);
        await connection.OpenAsync();

        var result = await driver.TestAsync(connection, CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.StartsWith("DuckDB v", result.ServerVersion);
    }

    /// <summary>
    /// One reader, and the generic write side a DuckDB file takes as a target: the staging table and the
    /// <c>ChangeApply</c> and <c>DeleteInsert</c> writers.
    /// <para>
    /// The generic <see cref="BatchReloadReader"/>, not a DuckDB-specific one —
    /// <c>DuckDbQueryReader</c> is retired now that a query-shaped source is a property of
    /// <c>SourceTableSpec</c> rather than a reader Kind of its own.
    /// </para>
    /// </summary>
    [Fact]
    public void OffersOneReaderAndTheGenericWriteSide()
    {
        var driver = new DuckDbDriver();

        Assert.Equal(GenericDriverKinds.BatchReload, Assert.Single(driver.Readers).Kind);
        Assert.Equal(GenericDriverKinds.StagingTable, Assert.Single(driver.StagingProviders).Kind);
        Assert.Equal([GenericDriverKinds.ChangeApply, GenericDriverKinds.DeleteInsert], driver.Writers.Select(w => w.Kind));
    }

    /// <summary>
    /// The generic reload reader implements auto-segment expansion (unlike the retired
    /// <c>DuckDbQueryReader</c>, which had no equivalent) — the capability endpoint derives this from
    /// the interface rather than from a list, so this is what the SPA's reader picker will say about it.
    /// </summary>
    [Fact]
    public void TheReader_CanExpandSegments()
    {
        var registry = new DriverRegistry();
        registry.Register(new DuckDbDriver());

        var capability = Assert.Single(registry.Describe(DriverIds.DuckDb)!.Readers);

        Assert.True(capability.SupportsSegmentation);
        Assert.False(capability.DetectsDeletes);
    }
}

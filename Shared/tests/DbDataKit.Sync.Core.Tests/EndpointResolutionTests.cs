using DbDataKit.Sync.Core.Config;
using Xunit;

namespace DbDataKit.Sync.Core.Tests;

/// <summary>
/// A replication owns its endpoints and a table mapping inherits them unless it says otherwise, and every table is in its connection's database.
/// </summary>
public sealed class EndpointResolutionTests
{
    private static ReplicationTaskConfig Task(EndpointRef? source = null, EndpointRef? target = null) => new()
    {
        Name = "crm-sync",
        Scheduling = new SchedulingConfig { Mode = ScheduleMode.Continuous, FrequencySeconds = 15 },
        ChangeProcessing = new ChangeProcessingConfig
        {
            Reader = new ReaderConfig { Kind = "Watermark" },
            Cache = new CacheConfig { Kind = "MsSqlStagingTable" },
            Writer = new WriterConfig { Kind = "MsSqlMerge" },
        },
        Endpoints = new TaskEndpoints { Source = source, Target = target },
    };

    private static readonly EndpointRef Src = new() { ConnectionName = "src-conn" };
    private static readonly EndpointRef Tgt = new() { ConnectionName = "tgt-conn" };

    private static readonly Dictionary<string, ConnectionConfig> Connections = new[]
    {
        Connection("src-conn", "AppDb"), Connection("tgt-conn", "ArchiveDb"), Connection("other-conn", "OtherDb"), Connection("s2", "AppDb"),
        Connection("ora", "ORCLPDB", DriverIds.Oracle), Connection("nameless", null), Connection("pg-nameless", null, DriverIds.Postgres),
        new ConnectionConfig { Name = "by-string", DriverType = DriverIds.MsSql, AuthMode = AuthMode.None, ConnectionString = "Server=h;Initial Catalog=Reporting" },
    }.ToDictionary(c => c.Name);

    private static ConnectionConfig Connection(string name, string? database, string driver = DriverIds.MsSql) => new() { Name = name, DriverType = driver, Host = "h", Database = database, AuthMode = AuthMode.None };

    private static ConnectionConfig Load(string name) => Connections[name];

    [Fact]
    public void MappingWithNoEndpoint_InheritsTheReplications_AndIsInItsConnectionsDatabase()
    {
        var resolved = EndpointResolution.ResolveSource(Task(Src, Tgt), new SourceTableSpec { Table = "Orders" }, Load);

        Assert.Equal("src-conn", resolved.ConnectionName);
        Assert.Equal("AppDb", resolved.Database);
        Assert.Equal("dbo", resolved.Schema);
        Assert.Equal("Orders", resolved.Table);
    }

    [Fact]
    public void MappingWithItsOwnConnection_IsInThatConnectionsDatabase()
    {
        var resolved = EndpointResolution.ResolveTarget(Task(Src, Tgt), new TableSpec { ConnectionName = "other-conn", Table = "Orders" }, Load);

        Assert.Equal(("other-conn", "OtherDb"), (resolved.ConnectionName, resolved.Database));
    }

    [Theory]
    [InlineData("by-string", "Reporting")]
    [InlineData("ora", "")]
    [InlineData("pg-nameless", "")]
    public void TheDatabaseComesFromTheConnection(string connection, string database)
    {
        var resolved = EndpointResolution.ResolveSource(Task(), new SourceTableSpec { ConnectionName = connection, Table = "Orders" }, Load);

        Assert.Equal(database, resolved.Database);
    }

    [Fact]
    public void ASqlServerConnectionThatNamesNoDatabase_IsRefusedNamingIt()
    {
        var ex = Assert.Throws<ConfigValidationException>(() => EndpointResolution.ResolveSource(Task(), new SourceTableSpec { ConnectionName = "nameless", Table = "Orders" }, Load));

        Assert.Contains("'nameless' names no database", ex.Message);
    }

    [Fact]
    public void Filter_SurvivesResolution()
    {
        var resolved = EndpointResolution.ResolveSource(Task(Src, Tgt), new SourceTableSpec { Table = "Orders", Filter = "Status = 'Active'" }, Load);

        Assert.Equal("Status = 'Active'", resolved.Filter);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NothingToInheritAndNothingSet_SaysWhichSide(string? own)
    {
        var ex = Assert.Throws<ConfigValidationException>(() => EndpointResolution.ResolveSource(Task(), new SourceTableSpec { ConnectionName = own, Table = "Orders" }, Load));

        Assert.Contains("source connection", ex.Message);
        Assert.Contains("crm-sync", ex.Message);
    }

    [Fact]
    public void Validate_ChecksEveryMappingSide()
    {
        var mapping = new TableMappingConfig
        {
            Name = "orders",
            Sources = [new SourceTableSpec { Table = "Orders" }],
            Targets = [new TableSpec { Table = "Orders" }],
        };

        EndpointResolution.Validate(Task(Src, Tgt), mapping);                       // resolves: no throw
        Assert.Throws<ConfigValidationException>(() => EndpointResolution.Validate(Task(Src), mapping)); // target unset
    }
}

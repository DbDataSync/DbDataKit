using DbDataKit.Connections.Api;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Connectors.Tests;

/// <summary>The list of shipped connectors, and the one-to-one map from the suite's failure kinds to the connection APIs' kinds.</summary>
public sealed class ShippedConnectorsTests
{
    [Fact]
    public void Every_kind_of_the_suites_failure_model_has_the_same_kind_in_the_connection_apis()
    {
        Assert.Equal(Enum.GetNames<ConnectionFailureKind>(), Enum.GetNames<ConnectionApiFailureKind>());
        foreach (var kind in Enum.GetValues<ConnectionFailureKind>())
        {
            var mapped = ApiFailures.From(new ConnectionFailure(kind, "code", null));
            Assert.Equal(kind.ToString(), mapped.Kind.ToString());
            Assert.Equal(ConnectionFailure.IsTemporaryKind(kind), mapped.IsTemporary);
        }
    }

    [Fact]
    public void The_shipped_connectors_name_the_apis_they_implement_and_every_database_engine_has_a_provider()
    {
        Assert.Equal(["files/1"], ShippedConnectors.All.Single(c => c.Name == "sftp").Apis.Select(a => a.ToString()));
        Assert.Equal(["http/1"], ShippedConnectors.All.Single(c => c.Name == "http").Apis.Select(a => a.ToString()));
        Assert.Equal(["database/1"], ShippedConnectors.All.Single(c => c.Name == EngineNames.FlightSql).Apis.Select(a => a.ToString()));
        Assert.Equal(["database/1"], ShippedConnectors.All.Single(c => c.Name == EngineNames.Odbc).Apis.Select(a => a.ToString()));
        foreach (var database in ShippedConnectors.All.Where(c => c.Apis.Any(a => a.Name == "database")))
            Assert.True(ShippedConnectors.Databases.TryGet(database.Name, out _), database.Name);
    }
}

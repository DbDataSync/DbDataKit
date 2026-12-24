using DbDataKit.Connections.Postgres;
using DbDataKit.Connections.SqlServer;
using DbDataKit.Outbound;
using EnginePorts = DbDataKit.Dialect.EnginePorts;

namespace DbDataKit.Connections.Tests;

/// <summary>
/// Where a database connection goes, as every service's outbound list sees it: the stored address, the address a connection string names, the address written when a connection is saved from a
/// string, and the connections a list leaves out or whose secret names another address.
/// </summary>
public sealed class ConnectionDestinationsTests
{
    private static readonly ProviderRegistry Providers = new ProviderRegistry().Register(new SqlServerProvider()).Register(new PostgresProvider());

    private static ConnectionDefinition Load(string text) => ConnectionDefinitionLoader.LoadDatabaseConnection(text, addressRequired: false).Definition!;

    [Theory]
    [InlineData("sqlserver", "SQL01\\\\INST", null, "sql01", null)]
    [InlineData("postgres", "pg01.internal", 6432, "pg01.internal", 6432)]
    [InlineData("postgres", "PG01.Internal", null, "pg01.internal", null)]
    [InlineData("mssql", "sql01.internal", null, "sql01.internal", null)]
    [InlineData("fabric", "wh.datawarehouse.fabric.microsoft.com", null, "wh.datawarehouse.fabric.microsoft.com", null)]
    public void A_stored_address_is_its_host_and_port_or_the_engines_usual_port(string engine, string host, int? port, string expectedHost, int? expectedPort) =>
        Assert.Equal(new OutboundDestination(expectedHost, expectedPort ?? EnginePorts.Usual(engine)!.Value),
            ConnectionDestinations.Stored(new ConnectionDefinition { Engine = engine, Address = new AddressSpec { Host = host, Port = port } }));

    [Fact]
    public void A_stored_address_of_an_engine_with_no_usual_port_and_none_named_has_no_destination() =>
        Assert.Null(ConnectionDestinations.Stored(new ConnectionDefinition { Engine = "odbc", Address = new AddressSpec { Host = "legacy.internal" } }));

    [Fact]
    public void A_connection_saved_from_a_string_stores_the_host_and_port_it_names_and_keeps_the_rest()
    {
        const string text = "schema: connection/2\nname: sales\nengine: postgres\n# the reporting replica\nconnection_string: Host=pg01.internal;Port=6432;Database=sales\n";
        var saved = ConnectionDestinations.WithAddress(Providers, text);
        Assert.Contains("# the reporting replica", saved);
        Assert.Contains("connection_string: Host=pg01.internal;Port=6432;Database=sales", saved);
        var definition = Load(saved);
        Assert.Equal(("pg01.internal", 6432), (definition.Address!.Host, definition.Address.Port));
        Assert.Same(saved, ConnectionDestinations.WithAddress(Providers, saved));   // already there: nothing changes
    }

    [Fact]
    public void A_string_that_moved_replaces_the_stored_address_and_one_without_an_address_leaves_the_file()
    {
        const string text = "schema: connection/2\nname: sales\nengine: sqlserver\naddress:\n  host: sql01.internal\n  port: 1433\nconnection_string: Server=sql02.internal,14330;Database=sales\n";
        var definition = Load(ConnectionDestinations.WithAddress(Providers, text));
        Assert.Equal(("sql02.internal", 14330), (definition.Address!.Host, definition.Address.Port));

        const string secret = "schema: connection/2\nname: sales\nengine: postgres\nconnection_string_secret: env:SALES\n";
        Assert.Equal(secret, ConnectionDestinations.WithAddress(Providers, secret));   // the service cannot read it: the address is entered by hand
        Assert.Equal("pg09.internal", Load(ConnectionDestinations.WithAddress(Providers, secret, "Host=pg09.internal;Database=sales")).Address!.Host);
        const string socket = "schema: connection/2\nname: sales\nengine: postgres\nconnection_string: Host=/var/run/postgresql;Database=sales\n";
        Assert.Equal(socket, ConnectionDestinations.WithAddress(Providers, socket));
    }

    [Fact]
    public void A_list_flags_the_connections_it_leaves_out_and_a_secret_that_names_another_address_whatever_the_list()
    {
        var connections = new Dictionary<string, ConnectionDefinition>
        {
            ["listed"] = Load("schema: connection/2\nname: listed\nengine: postgres\naddress: { host: pg01.internal, port: 5432, database: d }\n"),
            ["off"] = Load("schema: connection/2\nname: off\nengine: postgres\naddress: { host: pg02.internal, port: 5432, database: d }\n"),
            ["moved"] = Load("schema: connection/2\nname: moved\nengine: postgres\naddress: { host: pg01.internal, port: 5432 }\nconnection_string_secret: env:MOVED\n"),
            ["blind"] = Load("schema: connection/2\nname: blind\nengine: postgres\nconnection_string_secret: env:BLIND\n"),
            ["duck"] = Load("schema: connection/2\nname: duck\nengine: duckdb\naddress: { database: /data/x.duckdb }\n"),
        };
        string? Secret(ConnectionDefinition d) => d.Name == "moved" ? "Host=pg09.internal;Database=d" : null;
        var list = OutboundList.Parse(["tcp://pg01.internal:5432", "tcp://pg09.internal:5432"], "test");

        var found = ConnectionDestinations.Problems(Providers, connections.Keys, n => connections.GetValueOrDefault(n), list, "the Gateway", Secret);
        Assert.Equal(["off", "moved", "blind"], found.Select(p => p.Connection));
        Assert.Contains("pg01.internal:5432", found[1].Problem);
        Assert.Equal("pg09.internal:5432", found[1].Destination);
        Assert.Contains("the Gateway cannot tell", found[2].Problem);

        var open = ConnectionDestinations.Problems(Providers, connections.Keys, n => connections.GetValueOrDefault(n), OutboundList.Unrestricted, "the Gateway", Secret);
        Assert.Equal("moved", Assert.Single(open).Connection);
        Assert.Empty(ConnectionDestinations.Problems(Providers, connections.Keys, n => connections.GetValueOrDefault(n), OutboundList.Unrestricted, "the Gateway"));
    }
}

using DbDataKit.Dialect;
using Xunit;

namespace DbDataKit.Dialect.Abstractions.Tests;

public class EnginePortsTests
{
    [Fact]
    public void An_alias_has_the_port_of_the_name_it_stands_for_in_any_case()
    {
        foreach (var (alias, name) in EngineNames.Aliases)
        {
            Assert.Equal(EnginePorts.Usual(name), EnginePorts.Usual(alias));
            Assert.Equal(EnginePorts.Usual(name), EnginePorts.Usual(" " + alias.ToUpperInvariant() + " "));
        }
    }

    [Fact]
    public void The_engines_reached_over_the_network_have_a_port_and_files_drivers_and_unknown_names_have_none()
    {
        foreach (var name in new[] { EngineNames.SqlServer, EngineNames.Fabric, EngineNames.Postgres, EngineNames.MySql, EngineNames.MariaDb, EngineNames.Oracle })
            Assert.InRange(EnginePorts.Usual(name)!.Value, 1, 65535);
        Assert.Equal(EnginePorts.Usual(EngineNames.SqlServer), EnginePorts.Usual(EngineNames.Fabric));
        Assert.Equal(EnginePorts.Usual(EngineNames.MySql), EnginePorts.Usual(EngineNames.MariaDb));
        foreach (var name in new[] { EngineNames.DuckDb, EngineNames.Sqlite, EngineNames.Odbc, EngineNames.FlightSql, EngineNames.Ansi, "nosuchengine", "", null })
            Assert.Null(EnginePorts.Usual(name));
    }
}

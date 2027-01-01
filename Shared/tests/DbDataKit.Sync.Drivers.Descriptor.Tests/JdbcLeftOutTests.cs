using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Descriptor;
using DbDataKit.Sync.Libraries;
using Xunit;

namespace DbDataKit.Sync.Drivers.Descriptor.Tests;

/// <summary>This project does not reference the JDBC driver, so a descriptor that names it sees what a build without JDBC says.</summary>
public sealed class JdbcLeftOutTests
{
    [Fact]
    public void AConnectionThatAsksForAJdbcDriverIsToldThatItIsNotInTheBuildAndHowToIncludeIt()
    {
        var repo = Directory.CreateTempSubdirectory("jdbc-left-out-").FullName;
        var folder = Directory.CreateDirectory(Path.Combine(repo, "drivers", "pg-jdbc")).FullName;
        File.WriteAllText(Path.Combine(folder, DriverLoader.DescriptorFileName),
            "id: pg-jdbc\nlibrary: ikvm\nbase: DbDataKit.Sync.Drivers.Jdbc.JdbcGenericDriver, DbDataKit.Sync.Drivers.Jdbc\n");
        var registry = new DriverRegistry();
        var errors = new List<string>();

        DriverLoader.LoadDescriptorDrivers(repo, new LibraryRegistry(repo), registry, (_, ex) => errors.Add(ex.Message));

        var refusal = Assert.Throws<InvalidOperationException>(() => registry.Get("pg-jdbc")).Message;
        Assert.Contains("the JDBC driver is not in this build", refusal);
        Assert.Contains("-p:SkipJdbc=false", refusal);
        Assert.Single(errors);
    }
}

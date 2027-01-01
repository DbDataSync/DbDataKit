using DbDataKit.Sync.Core.Config;
using Xunit;

namespace DbDataKit.Sync.Core.Tests;

public sealed class RenamedNamespacesTests
{
    [Theory]
    [InlineData("DbDataSync.Drivers.Jdbc.JdbcGenericDriver, DbDataSync.Drivers.Jdbc", "DbDataKit.Sync.Drivers.Jdbc.JdbcGenericDriver, DbDataKit.Sync.Drivers.Jdbc")]
    [InlineData("DbDataSync.TaskRunner.RunExecutor, DbDataSync.TaskRunner", "DbDataKit.Sync.Engine.RunExecutor, DbDataKit.Sync.Engine")]
    [InlineData("DbDataSync.Drivers.MsSql.MsSqlDriver", "DbDataKit.Sync.Drivers.MsSql.MsSqlDriver")]
    public void AnOldTypeName_IsWrittenWithTheNewNames(string old, string renamed) =>
        Assert.Equal(renamed, RenamedNamespaces.RenameTypeName(old));

    [Fact]
    public void ATypeNameOfTheNewNames_IsLeftAlone() =>
        Assert.Null(RenamedNamespaces.RenameTypeName("DbDataKit.Sync.Drivers.Jdbc.JdbcGenericDriver, DbDataKit.Sync.Drivers.Jdbc"));

    [Fact]
    public void AUsingOfAMovedDriver_NamesItsNewNamespace() =>
        Assert.Equal("DbDataKit.Sync.Drivers.Postgres", Assert.Single(RenamedNamespaces.Find("using DbDataSync.Drivers.Postgres;\n")).New);
}

using DbDataKit.Connections;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Server;

namespace DbDataKit.Server.Tests;

/// <summary>
/// A database connection saved on the console's Connections page from a connection string keeps the host and port the string names in its <c>address:</c>, visible, so each service's outbound
/// list is checked against them and a string that later names another address is refused where it opens.
/// </summary>
public sealed class ConsoleConnectionAddressTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddk-console-address-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ConsoleConnections _connections;

    public ConsoleConnectionAddressTests()
    {
        var settings = new ConsoleSettings(_directory, new Uri("https://localhost:0"));
        Directory.CreateDirectory(settings.Volume);
        _connections = new ConsoleConnections(settings, new EncryptedFileSecretStore(SecretKeys.StoreDirectory(settings.Volume), SecretKeys.Open(settings.Volume, new SecretKeyOptions())));
    }

    public void Dispose() => TestFolders.Delete(_directory);

    [Theory]
    [InlineData("postgres", "Host=pg01.internal;Port=6432;Database=sales", "pg01.internal", 6432)]
    [InlineData("sqlserver", "Server=tcp:sql01.internal,14330;Database=sales", "sql01.internal", 14330)]
    [InlineData("mysql", "Server=my01.internal;Database=sales", "my01.internal", 3306)]
    [InlineData("oracle", "Data Source=ora01.internal:1522/sales", "ora01.internal", 1522)]
    public void A_connection_saved_from_a_string_stores_its_host_and_port_in_its_address(string engine, string connectionString, string host, int port)
    {
        var (saved, diagnostics) = _connections.Save("sales", $"schema: connection/2\nname: sales\nengine: {engine}\nconnection_string: '{connectionString}'\n");
        Assert.True(saved, string.Join("\n", diagnostics.Select(d => d.Message)));
        var definition = ConnectionDefinitionLoader.LoadDatabaseFile(_connections.FileOf("sales")).Definition!;
        Assert.Equal((host, port), (definition.Address!.Host, definition.Address.Port));
        Assert.Equal(connectionString, definition.ConnectionString);
    }
}

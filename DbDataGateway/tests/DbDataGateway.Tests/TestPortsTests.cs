using System.Net;
using System.Net.Sockets;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Tests.Config;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace DbDataGateway.Tests;

/// <summary>A host given a port that something else took before it bound it is built again on a new port, and any other failure reaches the test.</summary>
public sealed class TestPortsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dbgateway-ports-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        TestFolder.Delete(_dir);
    }

    private WebApplication Host(int port) =>
        GatewayHost.Build([$"--Gateway:DataDirectory={_dir}", $"--Gateway:FlightSql:Listen=http://127.0.0.1:{port}", "--Gateway:Tls:Mode=None", "--Gateway:Management:Enabled=false"]);

    [Fact]
    public async Task A_start_on_a_port_taken_in_the_meantime_is_built_again_on_a_new_port()
    {
        // the port a test was handed is taken before its host binds it, as another connection or process can on Windows
        using var held = new TcpListener(IPAddress.Loopback, 0);
        if (OperatingSystem.IsWindows()) held.ExclusiveAddressUse = true;
        held.Start();
        var taken = ((IPEndPoint)held.LocalEndpoint).Port;
        var ports = new List<int>();

        await using var app = await TestPorts.StartAsync(() =>
        {
            var port = ports.Count == 0 ? taken : TestPorts.Free();
            ports.Add(port);
            return Host(port);
        });

        Assert.Equal(2, ports.Count);
        var address = Assert.Single(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses);
        Assert.Equal(ports[1], new Uri(address).Port);
        await app.StopAsync();
    }

    [Fact]
    public async Task A_port_that_stays_taken_fails_the_start_after_the_last_attempt_with_the_hosts_own_error()
    {
        using var held = new TcpListener(IPAddress.Loopback, 0);
        if (OperatingSystem.IsWindows()) held.ExclusiveAddressUse = true;
        held.Start();
        var taken = ((IPEndPoint)held.LocalEndpoint).Port;
        var attempts = 0;

        var failure = await Assert.ThrowsAnyAsync<Exception>(() => TestPorts.StartAsync(() =>
        {
            attempts++;
            return Host(taken);
        }));

        Assert.Equal(TestPorts.Attempts, attempts);
        Assert.True(TestPorts.IsAddressInUse(failure), failure.ToString());
    }
}

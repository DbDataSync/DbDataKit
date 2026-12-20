using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Apache.Arrow;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Client;
using Apache.Arrow.Flight.Sql;
using Apache.Arrow.Flight.Sql.Client;
using DbDataKit.Secrets.Store;
using DbDataKit.Testing;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;

namespace DbDataKit.Host.Front.Tests;

/// <summary>
/// The front's forwarding, on Kestrel (which signs nobody in) so it runs on every system: each request reaches its service with the front's header,
/// signed with the service's key; a header the client sent never does; the name the client asked for is kept; WebSockets and Flight SQL pass.
/// </summary>
public sealed class FrontForwardingTests : IAsyncLifetime
{
    private StandInService _service = null!;
    private WebApplication _front = null!;
    private int _webPort, _flightPort, _managementPort;

    public async ValueTask InitializeAsync()
    {
        _service = await StandInService.StartAsync();
        _webPort = TestPorts.Free();
        _flightPort = TestPorts.Free();
        _managementPort = TestPorts.Free();
        _front = WindowsFront.Build(new FrontOptions
        {
            Routes =
            [
                new FrontRoute("console", "web", _webPort, new Uri($"http://127.0.0.1:{_service.WebPort}/")),
                new FrontRoute("gateway", "flight", _flightPort, new Uri($"http://127.0.0.1:{_service.FlightPort}/"), Grpc: true),
                new FrontRoute("gateway", "management", _managementPort, new Uri($"http://127.0.0.1:{_service.WebPort}/"), Tunnel: true),
            ],
            Key = _ => _service.Key,
            HttpSys = false,
            Tls = false,
        });
        await _front.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _front.StopAsync();
        await _front.DisposeAsync();
        await _service.DisposeAsync();
    }

    [Fact]
    public async Task A_request_reaches_its_service_with_the_fronts_signed_header_and_never_with_the_clients_own()
    {
        using var client = new HttpClient { BaseAddress = new Uri($"http://localhost:{_webPort}") };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
        // what a client might send to pass for the front, or for a signed-in person
        var forged = HostFrontHeader.Sign(new FrontClaims("10.0.0.66", 1, "x", new FrontAccount("S-1-5-21-1-500", null, null, []), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), new byte[32]);
        request.Headers.TryAddWithoutValidation(HostFrontHeader.Name, forged);
        request.Headers.TryAddWithoutValidation("Authorization", "Negotiate abc=");
        var answer = await (await client.SendAsync(request)).Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        Assert.True(answer.GetProperty("fromFront").GetBoolean());
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("sid").ValueKind);
        Assert.NotEqual("10.0.0.66", answer.GetProperty("client").GetString());
        // the name the client asked for, not the service's own address
        Assert.Equal($"localhost:{_webPort}", answer.GetProperty("host").GetString());
        // the header is the service's alone: its first step removes it once it is checked; a Negotiate token is the front's
        Assert.Equal("", answer.GetProperty("header").GetString());
        Assert.Equal("", answer.GetProperty("authorization").GetString());
    }

    [Fact]
    public async Task The_service_sees_the_clients_address_and_not_the_fronts()
    {
        // the front connects to the service from 127.0.0.1; a client that connects from another loopback address is told apart by the header alone
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (context, ct) =>
            {
                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.InterNetwork, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp);
                try
                {
                    socket.Bind(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
                    await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, context.DnsEndPoint.Port), ct);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        using var client = new HttpClient(handler) { BaseAddress = new Uri($"http://localhost:{_webPort}") };
        var answer = await client.GetFromJsonAsync<JsonElement>("/whoami", TestContext.Current.CancellationToken);
        Assert.Equal("127.0.0.2", answer.GetProperty("client").GetString());
    }

    [Fact]
    public async Task A_request_to_the_services_own_port_carries_no_header_and_is_not_from_the_front()
    {
        using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_service.WebPort}") };
        var answer = await client.GetFromJsonAsync<JsonElement>("/whoami", TestContext.Current.CancellationToken);
        Assert.False(answer.GetProperty("fromFront").GetBoolean());
    }

    [Fact]
    public async Task A_websocket_passes_through_the_front()
    {
        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new Uri($"ws://localhost:{_webPort}/echo"), TestContext.Current.CancellationToken);
        await socket.SendAsync(Encoding.UTF8.GetBytes("through the front"), WebSocketMessageType.Text, true, TestContext.Current.CancellationToken);
        var buffer = new byte[1024];
        var received = await socket.ReceiveAsync(buffer, TestContext.Current.CancellationToken);
        Assert.Equal("through the front", Encoding.UTF8.GetString(buffer, 0, received.Count));
    }

    [Fact]
    public async Task A_flight_sql_query_passes_through_the_front_and_the_service_sees_the_client()
    {
        using var channel = GrpcChannel.ForAddress($"http://localhost:{_flightPort}");
        var rows = await FlightQuery.RunAsync(channel);
        Assert.Equal(1, rows);
        Assert.True(_service.FlightClients.TryDequeue(out var seen));
        Assert.True(IPAddress.IsLoopback(IPAddress.Parse(seen!)));
    }

    [Fact]
    public async Task A_management_listener_is_passed_through_unopened_so_the_service_answers_the_client_itself()
    {
        using var client = new HttpClient { BaseAddress = new Uri($"http://localhost:{_managementPort}") };
        using var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
        request.Headers.TryAddWithoutValidation(HostFrontHeader.Name, "v1.forged.x");
        var answer = await (await client.SendAsync(request, TestContext.Current.CancellationToken)).Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        // the front added nothing and the service's first step dropped the client's header: what it sees is the connection, which is the front's
        Assert.False(answer.GetProperty("fromFront").GetBoolean());
        Assert.Equal("", answer.GetProperty("header").GetString());
        Assert.Equal($"localhost:{_managementPort}", answer.GetProperty("host").GetString());
    }
}

/// <summary>A Flight SQL statement, as a driver runs it: its flight's info, then each endpoint's rows.</summary>
internal static class FlightQuery
{
    public static async Task<int> RunAsync(GrpcChannel channel)
    {
        var client = new FlightSqlClient(new FlightClient(channel));
        var options = new FlightCallOptions();
        var info = await client.ExecuteAsync("SELECT 1 AS one", default, options);
        var rows = 0;
        foreach (var endpoint in info.Endpoints)
            await foreach (var batch in client.DoGetAsync(endpoint.Ticket, options))
            {
                Assert.Equal(1, ((Int32Array)batch.Column(0)).GetValue(0));
                rows += batch.Length;
            }
        return rows;
    }

}

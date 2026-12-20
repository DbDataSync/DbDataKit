using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using Apache.Arrow;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Server;
using DbDataKit.Hosting;
using DbDataKit.Secrets.Store;
using DbDataKit.Testing;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Front.Tests;

/// <summary>
/// A service behind the front, standing in for the console or the Gateway: it checks the front's header with its key (the first step of every
/// service's pipeline), and answers with what it believes of the request, echoes a WebSocket, and serves Flight SQL over HTTP/2.
/// </summary>
internal sealed class StandInService : IAsyncDisposable
{
    public byte[] Key { get; } = HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32));

    public WebApplication App { get; private set; } = null!;

    public int WebPort { get; private set; }

    public int FlightPort { get; private set; }

    /// <summary>The client address the Flight server saw for each call.</summary>
    public ConcurrentQueue<string> FlightClients { get; } = new();

    public static async Task<StandInService> StartAsync()
    {
        var service = new StandInService();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        service.WebPort = TestPorts.Free();
        service.FlightPort = TestPorts.Free();
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.Listen(IPAddress.Loopback, service.WebPort, l => l.Protocols = HttpProtocols.Http1AndHttp2);
            kestrel.Listen(IPAddress.Loopback, service.FlightPort, l => l.Protocols = HttpProtocols.Http2);
        });
        builder.Services.AddSingleton(service);
        builder.Services.AddGrpc().AddFlightServer<OneRowFlight>();
        var app = builder.Build();
        app.UseHostFront(new HostFrontKeys(() => [service.Key]));
        app.UseWebSockets();
        app.MapGet("/whoami", (HttpContext context) => Results.Json(new
        {
            client = context.Connection.RemoteIpAddress?.ToString(),
            host = context.Request.Host.Value,
            fromFront = HostFront.Of(context) is not null,
            sid = HostFront.Of(context)?.Account?.Sid,
            header = context.Request.Headers[HostFrontHeader.Name].ToString(),
            authorization = context.Request.Headers.Authorization.ToString(),
        }));
        app.Map("/echo", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            var buffer = new byte[1024];
            var received = await socket.ReceiveAsync(buffer, CancellationToken.None);
            await socket.SendAsync(buffer.AsMemory(0, received.Count), WebSocketMessageType.Text, true, CancellationToken.None);
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        });
        app.MapFlightEndpoint();
        await app.StartAsync();
        service.App = app;
        return service;
    }

    public async ValueTask DisposeAsync()
    {
        await App.StopAsync();
        await App.DisposeAsync();
    }

    /// <summary>A Flight SQL server that answers every statement with one row of one column, <c>one = 1</c>, and records who asked.</summary>
    private sealed class OneRowFlight(StandInService service) : FlightServer
    {
        private static readonly RecordBatch Row = new RecordBatch.Builder().Append("one", false, c => c.Int32(a => a.Append(1))).Build();

        public override Task<FlightInfo> GetFlightInfo(FlightDescriptor request, ServerCallContext context)
        {
            service.FlightClients.Enqueue(context.GetHttpContext().Connection.RemoteIpAddress?.ToString() ?? "");
            return Task.FromResult(new FlightInfo(Row.Schema, request, [new FlightEndpoint(new FlightTicket("one"), [])]));
        }

        public override async Task DoGet(FlightTicket ticket, FlightServerRecordBatchStreamWriter responseStream, ServerCallContext context) =>
            await responseStream.WriteAsync(Row);
    }
}

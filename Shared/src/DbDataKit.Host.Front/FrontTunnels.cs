using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Front;

/// <summary>
/// The front's listeners that pass connections through unopened: each connection to the port is joined to a connection to the service's listener,
/// and bytes are copied both ways until either side closes. TLS runs from the client to the service, so the client sees the service's own
/// certificate; the service sees the front's address.
/// Design: docs/host-service.md#the-windows-front
/// </summary>
internal sealed class FrontTunnels(IReadOnlyList<FrontRoute> routes, IPAddress address, ILogger<FrontTunnels>? log = null) : BackgroundService
{
    private readonly List<TcpListener> _listeners = [];

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        // the ports are taken before the start returns, so a port in use fails the front's start
        foreach (var route in routes)
        {
            var listener = new TcpListener(address, route.Port);
            if (address.Equals(IPAddress.IPv6Any)) listener.Server.DualMode = true;
            listener.Start();
            _listeners.Add(listener);
        }
        return base.StartAsync(cancellationToken);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(routes.Select((route, i) => AcceptAsync(_listeners[i], route, stoppingToken)));

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var listener in _listeners) listener.Stop();
        await base.StopAsync(cancellationToken);
    }

    private async Task AcceptAsync(TcpListener listener, FrontRoute route, CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptSocketAsync(stop);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException && stop.IsCancellationRequested)
            {
                return;
            }
            _ = PassAsync(client, route, stop);
        }
    }

    private async Task PassAsync(Socket client, FrontRoute route, CancellationToken stop)
    {
        using var _ = client;
        using var service = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            using (var connect = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                connect.CancelAfter(TimeSpan.FromSeconds(15));
                await service.ConnectAsync(route.Destination.Host, route.Destination.Port, connect.Token);
            }
            await using var inbound = new NetworkStream(client, ownsSocket: false);
            await using var outbound = new NetworkStream(service, ownsSocket: false);
            var up = Copy(inbound, service, outbound, stop);
            var down = Copy(outbound, client, inbound, stop);
            await Task.WhenAll(up, down);
        }
        catch (Exception e) when (e is SocketException or IOException or OperationCanceledException)
        {
            // recovery: that connection ends, and the front serves the others
            if (!stop.IsCancellationRequested)
                log?.LogWarning(e, "The front could not pass a connection on port {Port} to the {Service}'s {Listener} listener at {Destination}.", route.Port, route.Service, route.Listener, route.Destination);
        }
    }

    // copies one way and then closes the other side for sending, so each side sees the other's end of stream
    private static async Task Copy(Stream from, Socket toSocket, Stream to, CancellationToken stop)
    {
        try
        {
            await from.CopyToAsync(to, stop);
        }
        finally
        {
            try { toSocket.Shutdown(SocketShutdown.Send); } catch (SocketException) { /* the other side closed first */ } catch (ObjectDisposedException) { /* closed */ }
        }
    }
}

/// <summary>The web server of a front whose every listener is passed through: it answers nothing.</summary>
internal sealed class NoServer : IServer
{
    public IFeatureCollection Features { get; } = new FeatureCollection();
    public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken cancellationToken) where TContext : notnull => Task.CompletedTask;
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public void Dispose() { }
}

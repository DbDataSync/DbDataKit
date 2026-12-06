using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// A listener on the Windows host's 127.0.0.1 only, standing in for a Windows service a container could reach through wslc's host loopback. It
/// answers one line per connection: <c>PING</c> with <c>PONG</c> and the caller's address.
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
public sealed class HostLoopbackListener(SpikeSettings settings, ILogger<HostLoopbackListener> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var listener = new TcpListener(IPAddress.Loopback, settings.Ports.HostLoopback);
        listener.Start();
        log.LogInformation("Listening on 127.0.0.1:{Port} for containers through host loopback.", settings.Ports.HostLoopback);
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(stop);
                _ = Task.Run(() => ServeAsync(client, stop), stop);
            }
        }
        catch (OperationCanceledException)
        {
            // the service is stopping
        }
        finally
        {
            listener.Stop();
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken stop)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                var line = (await reader.ReadLineAsync(stop))?.Trim() ?? "";
                var answer = line switch
                {
                    "PING" => $"PONG from the Windows host's loopback, to {client.Client.RemoteEndPoint}",
                    _ => $"unknown request '{line}'",
                };
                await writer.WriteLineAsync(answer);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException)
            {
                log.LogInformation(e, "A host loopback connection ended early.");
            }
        }
    }
}

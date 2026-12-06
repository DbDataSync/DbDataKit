using System.Data.Odbc;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// A listener on the Windows host's 127.0.0.1 only, standing in for a Windows service a container reaches through wslc's host loopback (the ODBC
/// proxy's path). It answers one line per connection: <c>PING</c> with <c>PONG</c> and the caller's address, and <c>ODBC mdx|dax|dmv</c> with the
/// first rows of that query run through the ODBC driver the owner named (<c>OdbcConnectionString</c>), as JSON on one line.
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
                    _ when line.StartsWith("ODBC ", StringComparison.Ordinal) => Odbc(line[5..].Trim()),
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

    private string Odbc(string kind)
    {
        var domain = settings.Domain;
        var query = kind switch { "mdx" => domain.SsasMdx, "dax" => domain.SsasDax, "dmv" => domain.SsasDmv, _ => "" };
        if (domain.OdbcConnectionString.Length == 0 || query.Length == 0)
            return JsonSerializer.Serialize(new { ok = false, kind, error = "no ODBC connection string or no query of this kind in the settings" });
        try
        {
            using var connection = new OdbcConnection(domain.OdbcConnectionString);
            connection.Open();
            using var command = new OdbcCommand(query, connection) { CommandTimeout = 60 };
            using var reader = command.ExecuteReader();
            var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
            var rows = new List<string>();
            while (rows.Count < 5 && reader.Read())
                rows.Add(string.Join(" | ", Enumerable.Range(0, reader.FieldCount).Select(i => Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture))));
            return JsonSerializer.Serialize(new { ok = true, kind, driver = connection.Driver, columns, rows });
        }
        catch (Exception e) when (e is OdbcException or InvalidOperationException)
        {
            return JsonSerializer.Serialize(new { ok = false, kind, error = e.ToString().ReplaceLineEndings(" | ") });
        }
    }
}

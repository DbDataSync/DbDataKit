using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Secrets.Store;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataKit.Host;

/// <summary>
/// The host API as the host serves it: each connection a container's relay carried is answered for that container's service, which the relay that
/// carried it names, never what a request says (<see cref="HostApiProtocol"/> has the calls): <c>key</c> gives a service its own key and refuses it
/// another service's, and <c>state</c> gives the state database the host's settings name, with no login and no password. The Runner's and the
/// Workspace's containers also ask for sandboxed runs (<c>limits</c>, <c>share</c>, <c>run</c>), which <see cref="Runs"/> serves; a <c>share</c> or a
/// <c>run</c> takes the rest of its connection.
/// Design: docs/host-service.md#the-host-api
/// </summary>
public sealed class HostApi(Func<string, byte[]> serviceKey, ILogger? log = null)
{
    private readonly ILogger log = log ?? NullLogger.Instance;

    /// <summary>The state database the host's settings name (<see cref="HostSettings.State"/>), which the call <c>state</c> answers; null when they name none.</summary>
    public HostStateDatabase? State { get; init; }

    /// <summary>The sandboxed runs the host serves, or null for a host that serves none: a call for a run is then answered as unavailable.</summary>
    public HostRuns? Runs { get; set; }

    /// <summary>Ends the calls that run when the host stops.</summary>
    public CancellationToken Stopping { get; init; }

    /// <summary>A connection from the container of <paramref name="service"/>: the end the relay's channel reads from and writes to.</summary>
    public Stream Accept(string service)
    {
        var (client, server) = PipeEnd.Pair();
        _ = Task.Run(() => ServeAsync(server, service));
        return client;
    }

    private async Task ServeAsync(Stream stream, string service)
    {
        await using var _ = stream;
        try
        {
            while (await ReadLineAsync(stream) is { } line)
            {
                if (RunCall(service, line) is { } call)
                {
                    // a share or a run holds the connection until it ends
                    if (call["call"]!.GetValue<string>() == "share")
                        await Runs!.ServeShareAsync(service, call["path"] is JsonValue p && p.TryGetValue<string>(out var path) ? path : null, stream, Stopping);
                    else
                        await Runs!.ServeRunAsync(service, call["request"], stream, Stopping);
                    return;
                }
                var answer = Answer(service, line);
                await stream.WriteAsync(Encoding.UTF8.GetBytes(answer.ToJsonString() + "\n"));
                await stream.FlushAsync();
            }
        }
        catch (InvalidDataException e)
        {
            // a line longer than the API takes: the connection ends, and the container may open another
            log.LogWarning("The {Service}'s container sent the host API {Problem}; the host closed that connection.", service, e.Message);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // the relay closed the connection
        }
        catch (Exception e) when (e is JsonException or System.Net.Sockets.SocketException)
        {
            log.LogWarning(e, "A call of the {Service}'s container ended on an error; the host closed that connection.", service);
        }
    }

    // a well-formed share or run that the runs serve on the connection itself, or null for a call Answer answers
    private JsonObject? RunCall(string service, string line)
    {
        if (Runs is null || !HostRuns.Callers.Contains(service)) return null;
        try
        {
            return JsonNode.Parse(line) is JsonObject request && request["api"] is JsonValue a && a.TryGetValue<int>(out var api) && api == HostApiProtocol.Version
                && request["call"] is JsonValue c && c.TryGetValue<string>(out var call) && call is "share" or "run" ? request : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The answer to one request line from the container of <paramref name="service"/>.</summary>
    internal JsonObject Answer(string service, string line)
    {
        JsonObject? request;
        try
        {
            request = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            request = null;
        }
        if (request is null) return Refuse(service, "a request is one JSON object on a line");
        var api = request["api"] is JsonValue a && a.TryGetValue<int>(out var v) ? v : (int?)null;
        if (api != HostApiProtocol.Version)
            return Refuse(service, $"this host speaks version {HostApiProtocol.Version} of the host API, and the request names {(api is null ? "none" : api.Value.ToString(System.Globalization.CultureInfo.InvariantCulture))}");
        var call = request["call"] is JsonValue c && c.TryGetValue<string>(out var s) ? s : null;
        switch (call)
        {
            case "key":
                var asked = request["service"] is JsonValue n && n.TryGetValue<string>(out var named) ? named : service;
                if (asked != service)
                {
                    log.LogWarning("The {Service}'s container asked the host for the {Asked}'s key; the host refused it.", service, asked);
                    return Refuse(service, $"the endpoint of the {service}'s container gives the {service}'s key only, never the {asked}'s");
                }
                var key = serviceKey(service);
                try
                {
                    return new JsonObject { ["key"] = Convert.ToBase64String(key) };
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(key);
                }
            case "state":
                // the same database for every service: what keeps them apart is each service's own login and schemas, which the service adds
                return new JsonObject
                {
                    ["state"] = State is null ? null : new JsonObject { ["engine"] = State.Engine, ["connection"] = State.Connection },
                };
            case "limits" or "share" or "run":
                if (!HostRuns.Callers.Contains(service))
                {
                    log.LogWarning("The {Service}'s container asked the host for a sandboxed run; the host refused it.", service);
                    return Refuse(service, $"the {service}'s container may not ask for sandboxed runs; only the Runner's and the Workspace's may");
                }
                if (Runs is null)
                    return new JsonObject { ["unavailable"] = "The host service serves no sandboxed runs here." };
                return Runs.LimitsAnswer();
            default:
                return Refuse(service, $"the host API has no call '{call}'");
        }
    }

    private static JsonObject Refuse(string service, string why) => new() { ["error"] = why };

    // one line of at most HostApiProtocol.MaxLine bytes, without its newline; null when the connection ends first
    private static async Task<string?> ReadLineAsync(Stream stream)
    {
        var buffer = new MemoryStream();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one) == 0) return null;
            if (one[0] == (byte)'\n') return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
            if (buffer.Length == HostApiProtocol.MaxLine) throw new InvalidDataException($"a line longer than {HostApiProtocol.MaxLine} bytes");
            buffer.WriteByte(one[0]);
        }
    }
}

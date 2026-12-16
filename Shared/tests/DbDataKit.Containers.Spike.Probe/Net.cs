using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>The network from inside a container: TCP connections (and a line sent and answered), and DNS as the container's resolver answers it.</summary>
internal static class Net
{
    /// <summary>Connects to each <c>host:port</c> word; with <c>--send</c>, sends that line and reads the first line of the answer.</summary>
    public static async Task<JsonObject> TcpAsync(Options options)
    {
        var timeout = TimeSpan.FromMilliseconds(options.Int("timeout-ms", 3000));
        var send = options.Get("send");
        // all at once, so a scan of many ports takes one timeout rather than one per port; the answers keep the order of the words
        var answers = await Task.WhenAll(options.Words.Select(target => ConnectAsync(target, send, timeout)));
        return new JsonObject { ["results"] = new JsonArray(answers.Select(a => (JsonNode)a).ToArray()) };
    }

    private static async Task<JsonObject> ConnectAsync(string target, string? send, TimeSpan timeout)
    {
        var colon = target.LastIndexOf(':');
        var host = target[..colon];
        var port = int.Parse(target[(colon + 1)..], System.Globalization.CultureInfo.InvariantCulture);
        var result = new JsonObject { ["target"] = target };
        var watch = Stopwatch.StartNew();
        using var cancel = new CancellationTokenSource(timeout);
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, cancel.Token);
            result["connected"] = true;
            result["ms"] = watch.ElapsedMilliseconds;
            result["remote"] = client.Client.RemoteEndPoint?.ToString();
            if (send is not null)
            {
                var stream = client.GetStream();
                await stream.WriteAsync(Encoding.UTF8.GetBytes(send + "\n"), cancel.Token);
                using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
                result["answer"] = await reader.ReadLineAsync(cancel.Token);
            }
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException or IOException)
        {
            result["connected"] = result["connected"]?.GetValue<bool>() ?? false;
            result["ms"] = watch.ElapsedMilliseconds;
            result["error"] = e is OperationCanceledException ? $"no answer within {timeout.TotalMilliseconds:0} ms" : e.Message;
        }
        return result;
    }

    /// <summary>A and AAAA records of each <c>--name</c>, SRV records of each <c>--srv</c>, and the resolver the container was given.</summary>
    public static async Task<JsonObject> DnsAsync(Options options)
    {
        var resolv = File.Exists("/etc/resolv.conf") ? File.ReadAllLines("/etc/resolv.conf") : [];
        var server = resolv.Select(l => l.Split(' ', '\t', StringSplitOptions.RemoveEmptyEntries))
            .Where(f => f.Length >= 2 && f[0] == "nameserver").Select(f => f[1]).FirstOrDefault();
        var names = new JsonArray();
        foreach (var name in options.All("name"))
        {
            var watch = Stopwatch.StartNew();
            try
            {
                var addresses = await Dns.GetHostAddressesAsync(name);
                names.Add(new JsonObject { ["name"] = name, ["ok"] = addresses.Length > 0, ["ms"] = watch.ElapsedMilliseconds, ["addresses"] = string.Join(" ", addresses.Select(a => a.ToString())) });
            }
            catch (SocketException e)
            {
                names.Add(new JsonObject { ["name"] = name, ["ok"] = false, ["ms"] = watch.ElapsedMilliseconds, ["error"] = e.Message });
            }
        }
        var services = new JsonArray();
        foreach (var name in options.All("srv"))
        {
            var watch = Stopwatch.StartNew();
            try
            {
                if (server is null) throw new IOException("/etc/resolv.conf names no nameserver");
                var records = await DbDataKit.Kerberos.DnsSrv.SrvAsync(name, IPAddress.Parse(server), TimeSpan.FromSeconds(5));
                services.Add(new JsonObject
                {
                    ["name"] = name, ["ok"] = records.Count > 0, ["ms"] = watch.ElapsedMilliseconds,
                    ["records"] = new JsonArray(records.Select(r => (JsonNode)JsonValue.Create($"{r.Target}:{r.Port} priority {r.Priority} weight {r.Weight}")!).ToArray()),
                });
            }
            catch (Exception e) when (e is SocketException or IOException or OperationCanceledException or InvalidDataException)
            {
                services.Add(new JsonObject { ["name"] = name, ["ok"] = false, ["ms"] = watch.ElapsedMilliseconds, ["error"] = e.Message });
            }
        }
        return new JsonObject
        {
            ["resolvConf"] = string.Join(" | ", resolv.Where(l => !l.StartsWith('#'))),
            ["names"] = names,
            ["srv"] = services,
        };
    }
}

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
                var records = await SrvAsync(name, IPAddress.Parse(server), TimeSpan.FromSeconds(5));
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

    internal sealed record SrvRecord(string Target, int Port, int Priority, int Weight);

    /// <summary>
    /// The SRV records of <paramref name="name"/>, asked of <paramref name="server"/> over UDP, and over TCP when the answer was cut (a domain
    /// with many controllers answers more than a UDP message holds). .NET has no SRV lookup of its own.
    /// </summary>
    internal static async Task<List<SrvRecord>> SrvAsync(string name, IPAddress server, TimeSpan timeout)
    {
        var query = Query(name, type: 33);
        using var cancel = new CancellationTokenSource(timeout);
        byte[] answer;
        using (var udp = new UdpClient(server.AddressFamily))
        {
            await udp.SendAsync(query, new IPEndPoint(server, 53), cancel.Token);
            answer = (await udp.ReceiveAsync(cancel.Token)).Buffer;
        }
        if ((answer[2] & 0x02) != 0)
        {
            using var tcp = new TcpClient(server.AddressFamily);
            await tcp.ConnectAsync(server, 53, cancel.Token);
            var stream = tcp.GetStream();
            var framed = new byte[query.Length + 2];
            BinaryPrimitives.WriteUInt16BigEndian(framed, (ushort)query.Length);
            query.CopyTo(framed, 2);
            await stream.WriteAsync(framed, cancel.Token);
            var length = new byte[2];
            await stream.ReadExactlyAsync(length, cancel.Token);
            answer = new byte[BinaryPrimitives.ReadUInt16BigEndian(length)];
            await stream.ReadExactlyAsync(answer, cancel.Token);
        }
        return ParseSrv(answer);
    }

    internal static byte[] Query(string name, ushort type)
    {
        var message = new MemoryStream();
        var header = new byte[12];
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)Random.Shared.Next(ushort.MaxValue));
        header[2] = 0x01; // recursion desired
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), 1);
        message.Write(header);
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            message.WriteByte((byte)bytes.Length);
            message.Write(bytes);
        }
        message.WriteByte(0);
        var tail = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(tail, type);
        BinaryPrimitives.WriteUInt16BigEndian(tail.AsSpan(2), 1); // class IN
        message.Write(tail);
        return message.ToArray();
    }

    internal static List<SrvRecord> ParseSrv(byte[] message)
    {
        var rcode = message[3] & 0x0f;
        if (rcode != 0) throw new InvalidDataException($"the DNS server answered with code {rcode}" + (rcode == 3 ? " (no such name)" : ""));
        var questions = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(4));
        var answers = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(6));
        var at = 12;
        for (var i = 0; i < questions; i++)
        {
            ReadName(message, ref at);
            at += 4;
        }
        var records = new List<SrvRecord>();
        for (var i = 0; i < answers; i++)
        {
            ReadName(message, ref at);
            var type = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(at));
            var length = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(at + 8));
            var data = at + 10;
            if (type == 33)
            {
                var priority = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(data));
                var weight = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(data + 2));
                var port = BinaryPrimitives.ReadUInt16BigEndian(message.AsSpan(data + 4));
                var target = data + 6;
                records.Add(new SrvRecord(ReadName(message, ref target), port, priority, weight));
            }
            at = data + length;
        }
        return records;
    }

    // A name in a DNS message, following compression pointers (RFC 1035, 4.1.4); `at` moves past the name where it is written.
    internal static string ReadName(byte[] message, ref int at)
    {
        var labels = new List<string>();
        var position = at;
        var jumped = false;
        for (var hops = 0; hops < 64; hops++)
        {
            var length = message[position];
            if (length == 0)
            {
                if (!jumped) at = position + 1;
                return string.Join(".", labels);
            }
            if ((length & 0xc0) == 0xc0)
            {
                if (!jumped) at = position + 2;
                jumped = true;
                position = ((length & 0x3f) << 8) | message[position + 1];
                continue;
            }
            labels.Add(Encoding.ASCII.GetString(message, position + 1, length));
            position += 1 + length;
        }
        throw new InvalidDataException("a DNS name has too many compression pointers");
    }
}

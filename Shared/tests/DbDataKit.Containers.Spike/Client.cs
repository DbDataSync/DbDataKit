using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Containers.Spike;

/// <summary>
/// The checks a client makes through the front and to the containers' published ports, from this machine (<c>--source local</c>: S15 and S17) or
/// from the second machine (<c>--source remote</c>: S16, S17 and S18), and the sign-in to the container's own Negotiate endpoint (S21). Each writes
/// its records to <c>--out</c>. The front's certificate is the one spike.ps1 install made, so it is accepted whatever it is, and its subject is
/// recorded.
/// </summary>
internal static class Client
{
    private sealed class Endpoints
    {
        public required string Server { get; init; }
        public int FrontHttp { get; init; }
        public int FrontHttps { get; init; }
        public int Direct { get; init; }
        public int DirectH2c { get; init; }
        public string FrontHttpUrl => $"http://{Server}:{FrontHttp}";
        public string FrontHttpsUrl => $"https://{Server}:{FrontHttps}";
        public string DirectUrl => $"http://{Server}:{Direct}";
        public string DirectH2cUrl => $"http://{Server}:{DirectH2c}";
    }

    /// <summary>The handler every client call uses: no proxy, any certificate (recorded), and the local address of the last connection kept.</summary>
    private sealed class Handler
    {
        public string? Certificate;
        public EndPoint? LastLocal;

        public HttpClient Make(bool signIn, TimeSpan? timeout = null)
        {
            var handler = new SocketsHttpHandler
            {
                UseProxy = false,
                Credentials = signIn ? CredentialCache.DefaultCredentials : null,
                PreAuthenticate = false,
                #pragma warning disable CA5359 // a spike against a container server with a certificate it made itself; it records the certificate it was shown
                SslOptions = { RemoteCertificateValidationCallback = (_, certificate, _, _) => { Certificate = certificate?.Subject; return true; } },
                #pragma warning restore CA5359
                ConnectCallback = async (context, cancel) =>
                {
                    var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        await socket.ConnectAsync(context.DnsEndPoint, cancel);
                        LastLocal = socket.LocalEndPoint;
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch
                    {
                        socket.Dispose();
                        throw;
                    }
                },
            };
            return new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromMinutes(10) };
        }
    }

    public static async Task<int> FrontAsync(Options options)
    {
        var server = options.Get("server") ?? "localhost";
        var source = options.Get("source") ?? (server is "localhost" or "127.0.0.1" ? "local" : "remote");
        var output = options.Get("out") ?? Directory.GetCurrentDirectory();
        var mb = options.Int("mb", 1024);
        var endpoints = new Endpoints
        {
            Server = server,
            FrontHttp = options.Int("front-http", 18480),
            FrontHttps = options.Int("front-https", 18443),
            Direct = options.Int("direct", 18490),
            DirectH2c = options.Int("direct-h2c", 18491),
        };
        var records = new List<CheckRecord>();
        if (source == "local") records.Add(await Guard(new CheckRecord("S15", source, CheckTitles.Of("S15")), r => S15(r, endpoints)));
        else records.Add(await Guard(new CheckRecord("S16", source, CheckTitles.Of("S16")), r => S16(r, endpoints)));
        records.Add(await Guard(new CheckRecord("S17", source, CheckTitles.Of("S17")), r => S17(r, endpoints, mb)));
        if (source == "remote") records.Add(await Guard(new CheckRecord("S18", source, CheckTitles.Of("S18")), r => S18(r, endpoints)));
        foreach (var record in records)
        {
            record.Save(output);
            Console.WriteLine($"{record.Id} {record.Status} {string.Join("; ", record.Reasons)}");
        }
        return records.All(r => r.Passed) ? 0 : 1;
    }

    /// <summary>
    /// One piece of the S15 and S17 traffic on its own, for the lab's search for what makes the session's end hang:
    /// <c>client piece --name P [--mb N] [--hold SECONDS]</c>, where P is s15-front, s15-direct, s15-forged, dl-front-http, dl-front-h2, dl-direct,
    /// grpc-front, grpc-direct, abort-front, abort-direct, many (50 concurrent downloads) or keepalive. With <c>--hold</c> the process then waits, its
    /// connections open, so the session's end happens while they are.
    /// </summary>
    public static async Task<int> PieceAsync(Options options)
    {
        var name = options.Get("name") ?? "";
        var mb = options.Int("mb", name.StartsWith("many", StringComparison.Ordinal) ? 16 : 256);
        var e = new Endpoints { Server = "localhost", FrontHttp = 18480, FrontHttps = 18443, Direct = 18490, DirectH2c = 18491 };
        var handler = new Handler();
        using var client = handler.Make(signIn: false);
        async Task AbortAsync(string url)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            await using var stream = await response.Content.ReadAsStreamAsync();
            var buffer = new byte[1 << 16];
            long total = 0;
            while (total < (8 << 20) && await stream.ReadAsync(buffer) is var n and > 0) total += n;
            // leaves without reading the rest: the response and the connection are dropped mid-transfer
        }
        switch (name)
        {
            case "s15-front":
                Console.WriteLine(S(await GetJsonAsync(client, $"{e.FrontHttpUrl}/svc-a/echo"), "front.signed"));
                Console.WriteLine(S(await GetJsonAsync(client, $"{e.FrontHttpUrl}/svc-a/echo", "v1.e30.AAAA"), "front.signed"));
                break;
            case "s15-direct": Console.WriteLine(S(await GetJsonAsync(client, $"{e.DirectUrl}/echo"), "front.signed")); break;
            case "s15-forged": Console.WriteLine(S(await GetJsonAsync(client, $"{e.DirectUrl}/echo", "v1.e30.AAAA"), "front.refusal")); break;
            case "dl-front-http": Console.WriteLine(await DownloadAsync(client, $"{e.FrontHttpUrl}/svc-a/bytes?mb={mb}", HttpVersion.Version11)); break;
            case "dl-front-h2": Console.WriteLine(await DownloadAsync(client, $"{e.FrontHttpsUrl}/svc-a/bytes?mb={mb}", HttpVersion.Version20)); break;
            case "dl-direct": Console.WriteLine(await DownloadAsync(client, $"{e.DirectUrl}/bytes?mb={mb}", HttpVersion.Version11)); break;
            case "grpc-front": Console.WriteLine(await StreamAsync(client, $"{e.FrontHttpsUrl}/spike.Stream/Pull", 2000, 16384)); break;
            case "grpc-direct": Console.WriteLine(await StreamAsync(client, $"{e.DirectH2cUrl}/spike.Stream/Pull", 2000, 16384)); break;
            case "abort-front": await AbortAsync($"{e.FrontHttpUrl}/svc-a/bytes?mb={mb}"); break;
            case "abort-direct": await AbortAsync($"{e.DirectUrl}/bytes?mb={mb}"); break;
            case "many":
            case "many-front":
            case "many-direct":
            case "many-h2":
                // N downloads at once, each on a connection of its own (HTTP/1.1), through the front, straight from the published port, or both
                var count = options.Int("count", 50);
                await Task.WhenAll(Enumerable.Range(0, count).Select(async i =>
                {
                    using var own = new Handler().Make(signIn: false);
                    var viaFront = name == "many-front" || name == "many-h2" || (name == "many" && i % 2 == 0);
                    var url = name == "many-h2" ? $"{e.FrontHttpsUrl}/svc-a/bytes?mb={mb}" : viaFront ? $"{e.FrontHttpUrl}/svc-a/bytes?mb={mb}" : $"{e.DirectUrl}/bytes?mb={mb}";
                    await DownloadAsync(own, url, name == "many-h2" ? HttpVersion.Version20 : HttpVersion.Version11);
                }));
                Console.WriteLine($"{count} downloads of {mb} MiB");
                break;
            case "keepalive": Console.WriteLine(S(await GetJsonAsync(client, $"{e.FrontHttpUrl}/svc-a/echo"), "front.signed")); break;
            default: Console.Error.WriteLine("no piece " + name); return 2;
        }
        var hold = options.Int("hold", 0);
        if (hold > 0)
        {
            Console.WriteLine($"holding {hold} s");
            // on purpose: the lab holds the connections open while the session ends, for as long as it asks
            await Task.Delay(TimeSpan.FromSeconds(hold));
        }
        return 0;
    }

    public static async Task<int> NegotiateAsync(Options options)
    {
        var record = await Guard(new CheckRecord("S21", "remote", CheckTitles.Of("S21")), async r =>
        {
            var url = options.Get("url") ?? throw new ArgumentException("--url is required.");
            var handler = new Handler();
            using var client = handler.Make(signIn: true, TimeSpan.FromSeconds(60));
            using var response = await client.GetAsync(url);
            var body = await response.Content.ReadAsStringAsync();
            r.Measure("status", (int)response.StatusCode).Measure("answer", body.ReplaceLineEndings(" "));
            r.Require(response.IsSuccessStatusCode, $"the container's Negotiate endpoint signs the person in ({(int)response.StatusCode})");
            if (response.IsSuccessStatusCode && JsonNode.Parse(body) is { } json)
            {
                r.Measure("user", json["user"]?.ToString()).Measure("roles from LDAP", json["roleCount"]?.ToString());
                r.Require(json["roleCount"]?.GetValue<int>() > 0, "the person's groups were read from LDAP");
            }
        });
        record.Save(options.Get("out") ?? Directory.GetCurrentDirectory());
        Console.WriteLine($"{record.Id} {record.Status} {string.Join("; ", record.Reasons)}");
        return record.Passed ? 0 : 1;
    }

    private static async Task<CheckRecord> Guard(CheckRecord record, Func<CheckRecord, Task> check)
    {
        try
        {
            await check(record);
        }
        catch (Exception e)
        {
            record.Error("the check could not run", e);
        }
        return record;
    }

    private static async Task<JsonNode?> GetJsonAsync(HttpClient client, string url, string? header = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (header is not null) request.Headers.TryAddWithoutValidation(FrontHeader.Name, header);
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode) throw new HttpRequestException($"GET {url} answered {(int)response.StatusCode}: {body}");
        return JsonNode.Parse(body);
    }

    private static string S(JsonNode? node, string path)
    {
        foreach (var part in path.Split('.'))
            node = node is JsonObject o && o.TryGetPropertyValue(part, out var next) ? next : null;
        return node?.ToString() ?? "";
    }

    private static async Task S15(CheckRecord r, Endpoints e)
    {
        var handler = new Handler();
        using var anonymous = handler.Make(signIn: false);
        var through = await GetJsonAsync(anonymous, $"{e.FrontHttpUrl}/svc-a/echo");
        r.Measure("through the front: signed", S(through, "front.signed")).Measure("through the front: client address in the header", S(through, "front.client"))
            .Measure("through the front: the container's peer", S(through, "remote")).Measure("through the front: X-Forwarded-For", S(through, "headers.X-Forwarded-For"));
        r.Require(S(through, "front.signed") == "true", "the container trusts the header the front signed: " + S(through, "front.refusal"));
        var spoofed = await GetJsonAsync(anonymous, $"{e.FrontHttpUrl}/svc-a/echo", "v1.e30.AAAA");
        r.Require(S(spoofed, "front.signed") == "true", "a header a client sends through the front is replaced by the front's own");
        var direct = await GetJsonAsync(anonymous, $"{e.DirectUrl}/echo");
        r.Measure("to the container's published port: signed", S(direct, "front.signed")).Measure("to the container's published port: its peer", S(direct, "remote"));
        r.Require(S(direct, "front.signed") == "false", "a request to the container's port without the front is not signed");
        var forged = await GetJsonAsync(anonymous, $"{e.DirectUrl}/echo", "v1.e30.AAAA");
        r.Measure("a forged header straight to the container", S(forged, "front.refusal"));
        r.Require(S(forged, "front.signed") == "false", "a forged header is refused by the container");

        // Windows sign-in from this machine, as the account that runs the script: recorded, since this machine may sign in with NTLM only.
        try
        {
            using var signIn = handler.Make(signIn: true);
            var front = await GetJsonAsync(signIn, $"{e.FrontHttpUrl}/front/whoami");
            var echo = await GetJsonAsync(signIn, $"{e.FrontHttpUrl}/svc-a-auth/echo");
            r.Measure("signed in on this machine: the front saw", $"{S(front, "name")} by {S(front, "authenticationType")}, {S(front, "sidCount")} SIDs")
                .Measure("signed in on this machine: the container was told", $"{S(echo, "front.user")} by {S(echo, "front.authenticationType")}, {S(echo, "front.sidCount")} SIDs");
        }
        catch (HttpRequestException ex)
        {
            r.Measure("signed in on this machine", "failed: " + ex.Message);
        }
    }

    private static async Task S16(CheckRecord r, Endpoints e)
    {
        var handler = new Handler();
        using var signIn = handler.Make(signIn: true);
        var front = await GetJsonAsync(signIn, $"{e.FrontHttpUrl}/front/whoami");
        var echo = await GetJsonAsync(signIn, $"{e.FrontHttpUrl}/svc-a-auth/echo");
        r.Measure("by name: the front saw", $"{S(front, "name")} ({S(front, "userPrincipalName")}) by {S(front, "authenticationType")}, {S(front, "sidCount")} SIDs, from {S(front, "client")}")
            .Measure("by name: the container was told", $"{S(echo, "front.user")} by {S(echo, "front.authenticationType")}, {S(echo, "front.sidCount")} SIDs, client {S(echo, "front.client")}");
        r.Require(S(front, "authenticationType") == "Kerberos", $"a domain user signs in to the front by name with Kerberos (it was {S(front, "authenticationType")})");
        r.Require(S(echo, "front.signed") == "true" && S(echo, "front.user").Length > 0, "the container is told the person in the signed header");
        r.Require(int.TryParse(S(echo, "front.sidCount"), out var sids) && sids > 1, "the container is told the person's group SIDs");

        var address = (await Dns.GetHostAddressesAsync(e.Server)).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);
        if (address is null)
        {
            r.Measure("by address", "the server has no IPv4 address");
            return;
        }
        try
        {
            var byAddress = await GetJsonAsync(signIn, $"http://{address}:{e.FrontHttp}/front/whoami");
            r.Measure("by address: the front saw", $"{S(byAddress, "name")} by {S(byAddress, "authenticationType")}");
        }
        catch (HttpRequestException ex)
        {
            r.Measure("by address", "failed: " + ex.Message);
        }
    }

    private static async Task S17(CheckRecord r, Endpoints e, int mb)
    {
        var handler = new Handler();
        using var http11 = handler.Make(signIn: false);
        foreach (var (label, url, version) in new[]
        {
            ("through the front (HTTP)", $"{e.FrontHttpUrl}/svc-a/bytes?mb={mb}", HttpVersion.Version11),
            ("through the front (HTTPS)", $"{e.FrontHttpsUrl}/svc-a/bytes?mb={mb}", HttpVersion.Version20),
            ("to the container's published port", $"{e.DirectUrl}/bytes?mb={mb}", HttpVersion.Version11),
        })
        {
            var (bytes, ms, protocol) = await DownloadAsync(http11, url, version);
            r.Measure($"download {mb} MiB {label}", $"{Rate(bytes, ms)} ({protocol}, {ms} ms)");
            r.Require(bytes == (long)mb << 20, $"the download {label} was whole ({bytes} bytes)");
        }
        r.Measure("the front's certificate", handler.Certificate ?? "(not seen)");
        foreach (var (label, url) in new[] { ("through the front (HTTPS, HTTP/2)", $"{e.FrontHttpsUrl}/spike.Stream/Pull"), ("to the container's HTTP/2 port", $"{e.DirectH2cUrl}/spike.Stream/Pull") })
        {
            var (count, bytes, ms, status, message) = await StreamAsync(http11, url, 2000, 16384);
            r.Measure($"gRPC-framed stream {label}", $"{count} messages, {Rate(bytes, ms)}, grpc-status {status} ({message})");
            r.Require(count == 2000 && status == "0", $"the gRPC-framed stream {label} arrived whole with its trailers (grpc-status '{status}')");
        }
    }

    private static async Task S18(CheckRecord r, Endpoints e)
    {
        var handler = new Handler();
        using var client = handler.Make(signIn: false);
        var echo = await GetJsonAsync(client, $"{e.DirectUrl}/echo");
        var local = (handler.LastLocal as IPEndPoint)?.Address.ToString() ?? "";
        var seen = S(echo, "remote");
        r.Measure("this machine's address", local).Measure("the container saw", seen)
            .Measure("the container sees the client's address", seen.StartsWith(local + ":", StringComparison.Ordinal) ? "yes" : "no");
        r.Measured();
    }

    private static async Task<(long Bytes, long Ms, string Protocol)> DownloadAsync(HttpClient client, string url, Version version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url) { Version = version, VersionPolicy = HttpVersionPolicy.RequestVersionOrLower };
        var watch = Stopwatch.StartNew();
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        var buffer = new byte[1 << 16];
        long total = 0;
        int n;
        while ((n = await stream.ReadAsync(buffer)) > 0) total += n;
        return (total, watch.ElapsedMilliseconds, $"HTTP/{response.Version}");
    }

    private static async Task<(int Count, long Bytes, long Ms, string Status, string Message)> StreamAsync(HttpClient client, string url, int count, int size)
    {
        var body = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(1), 8);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(5), count);
        BinaryPrimitives.WriteInt32BigEndian(body.AsSpan(9), size);
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            Content = new ByteArrayContent(body),
        };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/grpc");
        request.Headers.TryAddWithoutValidation("te", "trailers");
        var watch = Stopwatch.StartNew();
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync();
        var prefix = new byte[5];
        var messages = 0;
        long bytes = 0;
        while (true)
        {
            var read = await stream.ReadAtLeastAsync(prefix, 5, throwOnEndOfStream: false);
            if (read < 5) break;
            var length = BinaryPrimitives.ReadInt32BigEndian(prefix.AsSpan(1));
            var payload = new byte[length];
            await stream.ReadExactlyAsync(payload);
            messages++;
            bytes += 5 + length;
        }
        var ms = watch.ElapsedMilliseconds;
        string Trailer(string name) => response.TrailingHeaders.TryGetValues(name, out var values) ? string.Join(",", values)
            : response.Headers.TryGetValues(name, out var headerValues) ? string.Join(",", headerValues) + " (as a header)" : "(none)";
        return (messages, bytes, ms, Trailer("grpc-status"), Trailer("grpc-message"));
    }

    private static string Rate(long bytes, long ms) => ms == 0 ? "-" : $"{bytes / 1048576.0 / (ms / 1000.0):F1} MiB/s";
}

/// <summary>The control client spike.ps1 uses: it asks the service for a check and waits for its record, which it prints and saves.</summary>
internal static class ControlClient
{
    public static async Task<int> RunAsync(string what, Options options)
    {
        var data = options.Get("data") ?? Program.DefaultData;
        var settings = SpikeSettings.Load(data);
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri($"http://localhost:{settings.Ports.Control}{Control.Prefix}/"), Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.Add(Control.TokenHeader, File.ReadAllText(settings.TokenFile).Trim());
        switch (what)
        {
            case "status":
                Console.WriteLine(await client.GetStringAsync("status"));
                return 0;
            case "soak-on":
            case "soak-off":
                Console.WriteLine(await (await client.PostAsync("soak/" + what[5..], null)).Content.ReadAsStringAsync());
                return 0;
            case "remove":
                Console.WriteLine(await (await client.PostAsync("remove", null)).Content.ReadAsStringAsync());
                return 0;
        }
        var arguments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in options.All("arg"))
        {
            var equals = pair.IndexOf('=');
            if (equals > 0) arguments[pair[..equals]] = pair[(equals + 1)..];
        }
        if (options.Flag("password-stdin")) arguments["password"] = Console.In.ReadLine() ?? "";
        using var started = await client.PostAsync("checks/" + what, new StringContent(JsonSerializer.Serialize(arguments), Encoding.UTF8, "application/json"));
        var job = await started.Content.ReadAsStringAsync();
        if (!started.IsSuccessStatusCode) throw new HttpRequestException($"The service refused the check {what}: {job}");
        var deadline = DateTimeOffset.UtcNow.AddMinutes(options.Int("timeout-min", 30));
        while (DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(2000);
            using var answer = JsonDocument.Parse(await client.GetStringAsync("jobs/" + job));
            if (!answer.RootElement.GetProperty("done").GetBoolean()) continue;
            var record = answer.RootElement.GetProperty("record");
            var status = record.GetProperty("status").GetString();
            Console.WriteLine(JsonSerializer.Serialize(record, SpikeSettings.Json));
            return status is "pass" or "measured" or "skipped" ? 0 : 1;
        }
        Console.Error.WriteLine($"The check {what} did not finish within {options.Int("timeout-min", 30)} minutes.");
        return 1;
    }
}
